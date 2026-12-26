using System.Reflection;
using System.Runtime.CompilerServices;

namespace CodexEngine.Runtime;

/// <summary>
/// Compiles the methods of game assemblies ahead of their first call. A method's first call otherwise compiles it on
/// the calling thread: the first shot, death or spawn of a kind stalls the frame it happens in. Run it on a background
/// thread while a level loads. Generic methods over unknown arguments cannot be prepared and still compile on first use.
/// </summary>
public static class JitWarmup
{
    private static int started;

    /// <summary>Starts preparing the given assemblies once per process on a background thread (of the usual priority: one below
    /// it, kept off a busy processor, holds up every garbage collection).</summary>
    public static void Start(params Assembly[] assemblies)=>Start(assemblies,null);

    /// <summary>The same; <paramref name="done"/> is told on that thread how many methods were prepared and how long it took.</summary>
    public static void Start(Assembly[] assemblies,Action<int,TimeSpan>? done)
    {
        if(Interlocked.Exchange(ref started,1)!=0)return;
        var thread=new Thread(()=>{var clock=System.Diagnostics.Stopwatch.StartNew();int n=Prepare(assemblies);done?.Invoke(n,clock.Elapsed);}){IsBackground=true,Name="JIT warm-up"};
        thread.Start();
    }

    /// <summary>An assembly and those it refers to whose names begin with one of the prefixes (a game's own and the engine's).</summary>
    public static Assembly[] WithReferences(Assembly own,params string[] prefixes)
    {
        var list=new List<Assembly>{own};
        foreach(var name in own.GetReferencedAssemblies())
            foreach(var prefix in prefixes)
                if(name.Name!.StartsWith(prefix,StringComparison.Ordinal)){try{list.Add(Assembly.Load(name));}catch(Exception e) when(e is IOException or BadImageFormatException){}break;}
        return list.ToArray();
    }

    /// <summary>Prepares every concrete, non-generic method and constructor. Returns how many were prepared.</summary>
    public static int Prepare(IEnumerable<Assembly> assemblies)
    {
        const BindingFlags all=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly;
        int prepared=0;
        foreach(var assembly in assemblies)
        {
            Type[] types;
            try{types=assembly.GetTypes();}
            catch(ReflectionTypeLoadException partial){types=partial.Types.Where(t=>t!=null).ToArray()!;}
            foreach(var type in types)
            {
                if(type.ContainsGenericParameters || type.IsInterface)continue;
                foreach(var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                {
                    if(method.IsAbstract || method.ContainsGenericParameters || (method.MethodImplementationFlags&MethodImplAttributes.InternalCall)!=0 || (method.Attributes&MethodAttributes.PinvokeImpl)!=0)continue;
                    try{RuntimeHelpers.PrepareMethod(method.MethodHandle);prepared++;}
                    catch(Exception error) when(error is ArgumentException or NotSupportedException or BadImageFormatException or TypeLoadException or InvalidOperationException){}
                }
            }
        }
        return prepared;
    }
}
