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

    /// <summary>The native functions a .NET assembly calls, by the name of the library it asks for.</summary>
    public static Dictionary<string, SortedSet<string>> Calls(string assembly)
    {
        var found = new Dictionary<string, SortedSet<string>>();
        using var reader = new PEReader(File.OpenRead(assembly));
        if (!reader.HasMetadata) return found;
        var data = reader.GetMetadataReader();
        foreach (var handle in data.MethodDefinitions)
        {
            var method = data.GetMethodDefinition(handle);
            if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) == 0 || method.GetImport() is not { Module.IsNil: false } import) continue;
            string library = data.GetString(data.GetModuleReference(import.Module).Name);
            if (!found.TryGetValue(library, out var names)) found[library] = names = new(StringComparer.Ordinal);
            names.Add(data.GetString(import.Name));
        }
        return found;
    }

    /// <summary>
    /// BRUTAL's Vulkan binding asks which system it is on before it looks for Vulkan's library, and knows no phone: there it looks for nothing and gives up.
    /// This answers its question "is it Linux?" with yes, in the copy that goes into the app, so that it looks for Linux's names; the app finds the
    /// library for those (Shell/). The call of five bytes becomes a constant of five. A version that knows phones is left as it is.
    /// </summary>
    /// <returns>The file is fit for phones. False: it is made in another way than this knows.</returns>
    public static bool FindVulkanOnPhones(string assembly)
    {
        byte[] file = File.ReadAllBytes(assembly);
        using var reader = new PEReader(new MemoryStream(file));
        var data = reader.GetMetadataReader();
        int question = 0;
        foreach (var handle in data.MemberReferences)
        {
            var member = data.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference || !data.StringComparer.Equals(data.GetTypeReference((TypeReferenceHandle)member.Parent).Name, nameof(OperatingSystem))) continue;
            if (data.StringComparer.Equals(member.Name, nameof(OperatingSystem.IsAndroid))) return true;
            if (data.StringComparer.Equals(member.Name, nameof(OperatingSystem.IsLinux))) question = System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(handle);
        }
        foreach (var handle in data.MethodDefinitions)
        {
            var method = data.GetMethodDefinition(handle);
            if (question == 0 || method.RelativeVirtualAddress == 0 || !data.StringComparer.Equals(method.Name, "LoadVulkanLibrary")) continue;
            var headers = reader.PEHeaders;
            int section = headers.GetContainingSectionIndex(method.RelativeVirtualAddress);
            int at = method.RelativeVirtualAddress - headers.SectionHeaders[section].VirtualAddress + headers.SectionHeaders[section].PointerToRawData;
            // (a small body has a head of one byte, another says how long its is)
            at += (file[at] & 3) == 2 ? 1 : (file[at + 1] >> 4) * 4;
            int length = reader.GetMethodBody(method.RelativeVirtualAddress).GetILReader().Length;
            Span<byte> call = [0x28, 0, 0, 0, 0], yes = [0x20, 1, 0, 0, 0];
            BitConverter.TryWriteBytes(call[1..], question);
            int place = file.AsSpan(at, length).IndexOf(call);
            if (place < 0) return file.AsSpan(at, length).IndexOf(yes) >= 0;
            yes.CopyTo(file.AsSpan(at + place));
            File.WriteAllBytes(assembly, file);
            return true;
        }
        return false;
    }
}
