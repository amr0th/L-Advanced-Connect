using System.Drawing;
using System.Drawing.Text;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Runtime.InteropServices;

namespace LConnectClone.Core;

/// <summary>Fonts by name: installed in Windows, in this program's "fonts" folder, or in the local L-Connect 3 installation.</summary>
public static class ThemeFonts
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LConnectClone", "fonts");
    private static readonly List<PrivateFontCollection> Extra = []; // one per font: together, GDI+ hides fonts of the same family
    private static readonly Lazy<Dictionary<string, FontFamily>> Families = new(Load);

    private static Dictionary<string, FontFamily> Load()
    {
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Lian-Li\L-Connect 3");
        var lconnect = Path.Combine(program, "Assets");
        foreach (var folder in new[] { Folder, Path.Combine(lconnect, @"ga2v\fonts"), Path.Combine(lconnect, @"tl-sensor\assets") }.Where(Directory.Exists))
            foreach (var file in Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ttf" or ".otf"))
                try { Collection().AddFontFile(file); }
                catch (Exception e) when (e is IOException or ArgumentException or ExternalException) { } // GDI+ cannot use some OpenType files
        foreach (var font in Embedded(new[] { Path.Combine(program, "lianli.ThemeEngine.dll"), Path.Combine(Folder, "lianli.ThemeEngine.dll") }.FirstOrDefault(File.Exists) ?? ""))
        {
            var memory = Marshal.AllocCoTaskMem(font.Length); // GDI+ needs it while the program runs
            Marshal.Copy(font, 0, memory, font.Length);
            try { Collection().AddMemoryFont(memory, font.Length); }
            catch (Exception e) when (e is ArgumentException or ExternalException or FileNotFoundException) { }
        }
        var families = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in new InstalledFontCollection().Families.Concat(Extra.SelectMany(c => c.Families))) families.TryAdd(family.Name, family);
        return families;
    }

    private static PrivateFontCollection Collection()
    {
        Extra.Add(new());
        return Extra[^1];
    }

    /// <summary>Fonts kept as resources of a .NET file. The file is only read: none of its code is loaded.</summary>
    private static List<byte[]> Embedded(string path)
    {
        var fonts = new List<byte[]>();
        if (!File.Exists(path)) return fonts;
        try
        {
            using var pe = new PEReader(new MemoryStream(File.ReadAllBytes(path)));
            var metadata = pe.GetMetadataReader();
            var section = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
            foreach (var resource in metadata.ManifestResources.Select(metadata.GetManifestResource).Where(r => r.Implementation.IsNil && metadata.GetString(r.Name).EndsWith(".resources")))
            {
                var start = (int)resource.Offset;
                var length = section.GetReader(start, 4).ReadInt32();
                using var reader = new ResourceReader(new MemoryStream([.. section.GetContent(start + 4, length)]));
                for (var entry = reader.GetEnumerator(); entry.MoveNext();)
                {
                    reader.GetResourceData((string)entry.Key, out var type, out var data); // asking for the value would deserialise objects
                    // A byte array is its length and then its bytes.
                    if (type == "ResourceTypeCode.ByteArray" && data.Length > 8 && BitConverter.ToUInt32(data, 4) is 0x00000100 or 0x4F54544F) fonts.Add(data[4..]);
                }
            }
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException or InvalidOperationException or NotSupportedException) { }
        return fonts;
    }

    public static bool Has(string name) => Families.Value.ContainsKey(Real(name));

    public static Font Create(string name, float size, FontStyle style)
    {
        var family = Families.Value.GetValueOrDefault(Real(name)) ?? new FontFamily("Arial");
        if (!family.IsStyleAvailable(style))
            style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.FirstOrDefault(family.IsStyleAvailable);
        return new Font(family, Math.Clamp(size, 1, 2000), style);
    }

    private static string Real(string name) => name is "俐方体11号" or "俐方體11號" ? "Cubic 11" : name;
}
