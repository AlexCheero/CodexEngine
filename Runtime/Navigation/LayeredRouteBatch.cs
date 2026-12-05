using CodexECS;

namespace CodexEngine.Navigation;

/// <summary>
/// Budgeted, job-parallel field builds for many routers (X10). Systems <see cref="Request"/> a rebuild of a router toward
/// a target; once a tick one ordered system calls <see cref="Run"/> (or <see cref="Start"/> and <see cref="Complete"/>),
/// which builds as many requests as the tick's budget allows, every field of them in parallel on the jobs, and leaves
/// the rest waiting for later ticks.
/// <para>
/// Order: routers that are <see cref="LayeredNavigation.Stale"/> (the grid refreshed since a field of theirs was built)
/// first, then the lower <c>priority</c>, then the lower <c>key</c>, then the earlier request. Requests are taken in that
/// order while they fit the budget; the first that does not fit ends the tick, so nothing overtakes a waiting request.
/// The first request that needs a build is always taken, whatever its size. Budgets count builds and cost units
/// (<see cref="LayeredNavigation.BuildCost"/>), never time, so every machine takes the same requests on the same tick,
/// and each field is a pure function of the grid and its goal: the results do not depend on the thread count.
/// </para>
/// <para>
/// Threads: call everything here from one thread. Between <see cref="Start"/> and <see cref="Complete"/>, the routers
/// being built answer nothing (do not query them) and their grid must not refresh; every other router may be queried.
/// Nothing allocated once the batch has grown to the load and every worker has built once (the first build of a class
/// allocates its field), while the grid stays within its capacity (<see cref="LayeredNavigationGrid.Reserve"/>).
/// </para>
/// </summary>
public sealed class LayeredRouteBatch
{
    private struct Entry
    {
        internal LayeredNavigation Router;
        internal NavPoint Target;
        internal int Mask,Priority;
        internal long Key,Sequence;
        internal bool Stale;
    }

    // The order of the tick: stale first, then priority, key and request order. A struct comparer: no boxing.
    private readonly struct Order(Entry[] entries):IComparer<int>
    {
        public int Compare(int a,int b)
        {
            ref readonly var x=ref entries[a];ref readonly var y=ref entries[b];
            if(x.Stale!=y.Stale)return x.Stale?-1:1;
            int c=x.Priority.CompareTo(y.Priority);
            if(c!=0)return c;
            c=x.Key.CompareTo(y.Key);
            return c!=0?c:x.Sequence.CompareTo(y.Sequence);
        }
    }

    private Entry[] entries;
    private int[] order;
    private int count;
    private long sequence;
    // The fields of the tick: router and class per build; the requests taken, in order.
    private LayeredNavigation[] jobRouter;
    private int[] jobProfile;
    private int jobs;
    private LayeredNavigation[] taken;
    private long[] takenKeys;
    private int takenCount,builtCost;
    private bool inFlight;
    private JobHandle handle;
    private readonly Action<int,int> buildRange;

    public LayeredRouteBatch(int capacity=64)
    {
        capacity=Math.Max(1,capacity);
        entries=new Entry[capacity];order=new int[capacity];
        taken=new LayeredNavigation[capacity];takenKeys=new long[capacity];
        jobRouter=new LayeredNavigation[capacity*4];jobProfile=new int[capacity*4];
        buildRange=BuildRange;
    }

    /// <summary>Requests waiting for a later tick.</summary>
    public int Pending=>count;
    /// <summary>The requests the last tick took, in the order taken (the keys: <see cref="TakenKey"/>).</summary>
    public int TakenCount=>takenCount;
    public long TakenKey(int i)=>takenKeys[(uint)i<(uint)takenCount?i:throw new ArgumentOutOfRangeException(nameof(i))];
    public LayeredNavigation Taken(int i)=>taken[(uint)i<(uint)takenCount?i:throw new ArgumentOutOfRangeException(nameof(i))];
    /// <summary>The fields the last tick built, and their cost units.</summary>
    public int BuiltCount=>jobs;
    public int BuiltCost=>builtCost;
    /// <summary>Whether builds started by <see cref="Start"/> are waiting for <see cref="Complete"/>.</summary>
    public bool InFlight=>inFlight;

    /// <summary>
    /// Asks for <paramref name="router"/> to rebuild every class of <paramref name="profileMask"/> toward a target, as
    /// <see cref="LayeredNavigation.Rebuild(NavPoint,int)"/> would, at a later <see cref="Run"/>. A router already waiting
    /// takes the new target, priority and key, and adds the classes. <paramref name="key"/> breaks ties (an entity id,
    /// a squad id); keep it unique. Until then the router keeps answering for its old fields.
    /// </summary>
    public void Request(LayeredNavigation router,NavPoint target,int profileMask,int priority,long key)
    {
        ArgumentNullException.ThrowIfNull(router);
        if(router.Building)throw new InvalidOperationException("The router is being built: Complete the batch first.");
        if(router.QueuedIn!=null && router.QueuedIn!=this)throw new InvalidOperationException("The router waits in another batch.");
        int slot;
        if(router.QueuedIn==this)
        {
            slot=router.QueuedSlot;
            profileMask|=entries[slot].Mask;
        }
        else
        {
            if(count==entries.Length)
            {
                Array.Resize(ref entries,count*2);Array.Resize(ref order,count*2);
            }
            slot=count++;
            router.QueuedIn=this;router.QueuedSlot=slot;
        }
        entries[slot]=new Entry{Router=router,Target=target,Mask=profileMask,Priority=priority,Key=key,Sequence=sequence++};
    }

    /// <summary>Withdraws a waiting request; false when the router was not waiting here.</summary>
    public bool Cancel(LayeredNavigation router)
    {
        if(router==null || router.QueuedIn!=this)return false;
        int slot=router.QueuedSlot;
        router.QueuedIn=null;
        count--;
        if(slot!=count)
        {
            entries[slot]=entries[count];
            entries[slot].Router.QueuedSlot=slot;
        }
        entries[count]=default;
        return true;
    }

    /// <summary>
    /// One tick: <see cref="Start"/> then <see cref="Complete"/>. Returns the fields built. Null <paramref name="jobs"/>
    /// builds on this thread.
    /// </summary>
    public int Run(JobScheduler jobs,int maxBuilds,int maxCost=int.MaxValue)
    {
        Start(jobs,maxBuilds,maxCost);
        Complete();
        return this.jobs;
    }

    /// <summary>
    /// Takes the requests that fit the budget (at most <paramref name="maxBuilds"/> field builds and
    /// <paramref name="maxCost"/> cost units; the first request that needs a build is taken whatever its size, and
    /// <paramref name="maxBuilds"/> 0 takes nothing) and starts their builds on <paramref name="jobs"/>, one job per
    /// field. Requests that need no build (goal and grid unchanged) are taken free. Snapping goals and choosing happen
    /// here, on this thread. The fields appear at <see cref="Complete"/>; with null jobs they are built here.
    /// </summary>
    public JobHandle Start(JobScheduler jobs,int maxBuilds,int maxCost=int.MaxValue)
    {
        if(inFlight)throw new InvalidOperationException("Complete the batch's builds first.");
        this.jobs=0;takenCount=0;builtCost=0;
        if(count==0 || maxBuilds<=0)return default;
        for(int i=0;i<count;i++){entries[i].Stale=entries[i].Router.Stale;order[i]=i;}
        HeapSort(order,count,new Order(entries));
        int builds=0;long cost=0;bool any=false;
        for(int i=0;i<count;i++)
        {
            ref var e=ref entries[order[i]];
            var router=e.Router;
            int n=router.PrepareBuild(e.Target,e.Mask,out _);
            long c=0;
            for(int k=0;k<n;k++)c+=router.BuildCost(router.DirtyProfile(k));
            if(n>0 && any && (builds+n>maxBuilds || cost+c>maxCost))break;
            router.CommitTargets(e.Target,e.Mask);
            if(this.jobs+n>jobRouter.Length)
            {
                Array.Resize(ref jobRouter,Math.Max(jobRouter.Length*2,this.jobs+n));
                Array.Resize(ref jobProfile,jobRouter.Length);
            }
            for(int k=0;k<n;k++){jobRouter[this.jobs]=router;jobProfile[this.jobs++]=router.DirtyProfile(k);}
            if(n>0){any=true;builds+=n;cost+=c;router.Building=true;}
            if(takenCount==taken.Length)
            {
                Array.Resize(ref taken,takenCount*2);Array.Resize(ref takenKeys,takenCount*2);
            }
            taken[takenCount]=router;takenKeys[takenCount++]=e.Key;
            router.QueuedIn=null;
            e.Router=null;
        }
        builtCost=(int)Math.Min(int.MaxValue,cost);
        // The rest keep their requests, packed down.
        int kept=0;
        for(int i=0;i<count;i++)
        {
            if(entries[i].Router==null)continue;
            if(kept!=i){entries[kept]=entries[i];entries[kept].Router.QueuedSlot=kept;}
            kept++;
        }
        Array.Clear(entries,kept,count-kept);
        count=kept;
        inFlight=true;
        if(this.jobs==0)return default;
        if(jobs==null || this.jobs==1 || jobs.ThreadCount==1){BuildRange(0,this.jobs);return default;}
        handle=jobs.ScheduleRange(this.jobs,1,buildRange,default,this.jobs);
        return handle;
    }

    /// <summary>Waits for the builds of <see cref="Start"/>; afterwards the routers taken answer from their new fields.</summary>
    public void Complete()
    {
        if(!inFlight)return;
        var h=handle;
        handle=default;
        try{h.Complete();}
        finally
        {
            inFlight=false;
            for(int i=0;i<takenCount;i++)taken[i].Building=false;
        }
    }

    // In place, no allocation (the framework's span sort boxes a struct comparer). The order is total, so any sort
    // gives the same result.
    private static void HeapSort(int[] a,int n,Order order)
    {
        for(int i=n/2-1;i>=0;i--)Down(a,i,n,order);
        for(int end=n-1;end>0;end--)
        {
            (a[0],a[end])=(a[end],a[0]);
            Down(a,0,end,order);
        }
    }
    private static void Down(int[] a,int i,int n,Order order)
    {
        while(true)
        {
            int largest=i,l=2*i+1,r=l+1;
            if(l<n && order.Compare(a[l],a[largest])>0)largest=l;
            if(r<n && order.Compare(a[r],a[largest])>0)largest=r;
            if(largest==i)return;
            (a[i],a[largest])=(a[largest],a[i]);
            i=largest;
        }
    }

    private void BuildRange(int start,int end)
    {
        for(int i=start;i<end;i++)jobRouter[i].BuildField(jobProfile[i]);
    }
}
