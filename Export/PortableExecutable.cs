using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace CodexEngine.Export;

/// <summary>What an export has to know of the programs and libraries it packs, read from the files: none is loaded.</summary>
public static class PortableExecutable
{
    /// <summary>The names of the libraries a native one needs, also those it loads at first use. Empty for a .NET assembly and for what is no library of Windows.</summary>
    public static List<string> Imports(byte[] file)
    {
        var names = new List<string>();
        try
        {
            using var reader = new PEReader(new MemoryStream(file));
            var headers = reader.PEHeaders;
            if (headers.PEHeader == null || headers.CorHeader != null) return names;
            Read(headers.PEHeader.ImportTableDirectory, 20, 12);
            Read(headers.PEHeader.DelayImportTableDirectory, 32, 4);

            void Read(DirectoryEntry table, int size, int nameAt)
            {
                if (table.RelativeVirtualAddress == 0) return;
                for (int entry = Offset(table.RelativeVirtualAddress); entry >= 0 && entry + size <= file.Length; entry += size)
                {
                    int name = Offset(BitConverter.ToInt32(file, entry + nameAt));
                    if (BitConverter.ToInt32(file, entry + nameAt) == 0 || name < 0 || name >= file.Length) return;
                    int end = Array.IndexOf(file, (byte)0, name);
                    if (end < 0) return;
                    names.Add(Encoding.ASCII.GetString(file, name, end - name));
                }
            }
            int Offset(int address)
            {
                int section = headers.GetContainingSectionIndex(address);
                return section < 0 ? -1 : address - headers.SectionHeaders[section].VirtualAddress + headers.SectionHeaders[section].PointerToRawData;
            }
        }
        catch (BadImageFormatException) { }
        return names;
    }

    /// <summary>A library of the Visual C++ runtime, which Windows does not bring.</summary>
    public static bool IsVcRuntime(string library) => new[] { "vcruntime140", "msvcp140", "concrt140", "vcomp140", "vccorlib140" }.Any(n => library.StartsWith(n, StringComparison.OrdinalIgnoreCase));

    /// <summary>The program opens no console window.</summary>
    public static bool IsWindowed(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        return reader.PEHeaders.PEHeader?.Subsystem == Subsystem.WindowsGui;
    }

    /// <summary>The file carries a signature. Whether Windows trusts it is not asked. False also for what is no program or library of Windows.</summary>
    public static bool IsSigned(string path)
    {
        try
        {
            using var reader = new PEReader(File.OpenRead(path));
            return reader.PEHeaders.PEHeader?.CertificateTableDirectory.Size > 0;
        }
        catch (BadImageFormatException) { return false; }
    }

    /// <summary>A constant of a type in a .NET assembly: a bool's value, or null when there is no such type or constant.</summary>
    public static bool? Constant(string assembly, string space, string type, string field)
    {
        using var reader = new PEReader(File.OpenRead(assembly));
        if (!reader.HasMetadata) return null;
        var data = reader.GetMetadataReader();
        foreach (var handle in data.TypeDefinitions)
        {
            var its = data.GetTypeDefinition(handle);
            if (!data.StringComparer.Equals(its.Name, type) || !data.StringComparer.Equals(its.Namespace, space)) continue;
            foreach (var f in its.GetFields())
            {
                var definition = data.GetFieldDefinition(f);
                if (!data.StringComparer.Equals(definition.Name, field) || definition.GetDefaultValue() is not { IsNil: false } value) continue;
                var constant = data.GetConstant(value);
                if (constant.TypeCode == ConstantTypeCode.Boolean) return data.GetBlobReader(constant.Value).ReadBoolean();
            }
        }
        return null;
    }
}
