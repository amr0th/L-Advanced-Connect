using System.Collections;
using System.Drawing;
using System.Formats.Nrbf;

namespace LAdvancedConnect.Core;

public abstract record ThemeElement
{
    public int X { get; init; }
    public int Y { get; init; }
    public string Data { get; init; } = "";
    public string Sub { get; init; } = "";
}

public sealed record ThemeImage(byte[] Image) : ThemeElement;
/// <summary>The video behind the theme, with one still frame of it.</summary>
public sealed record ThemeVideo(byte[]? Frame) : ThemeElement;

public sealed record ThemeText : ThemeElement
{
    public string Text { get; init; } = "";
    public string Font { get; init; } = "Arial";
    public float Size { get; init; }
    public float OriginalSize { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public Color Color { get; init; }
    public Color SecondColor { get; init; }
    /// <summary>0 is a plain colour; 1 to 4 are the GDI+ gradient modes plus one.</summary>
    public int Gradient { get; init; }
    /// <summary>0 left, 1 centre, 2 right.</summary>
    public int Align { get; init; }
    public int LineHeight { get; init; }
}

public abstract record ThemeGauge : ThemeElement
{
    public bool Reverse { get; init; }
    public Color Front { get; init; }
    public Color Back { get; init; }
    public Color Second { get; init; }
    public bool Gradient { get; init; }
    public bool Blocks { get; init; }
    public int Block { get; init; }
    public int Gap { get; init; }
    public bool HideBack { get; init; }
}

public sealed record ThemeBar : ThemeGauge
{
    /// <summary>0 to the right, 1 to the left, 2 down, 3 up.</summary>
    public int Direction { get; init; }
    public int Length { get; init; }
    public int Thickness { get; init; }
    public int Radius { get; init; }
    public int Border { get; init; }
    public bool FillBack { get; init; }
}

public sealed record ThemeRing : ThemeGauge
{
    public int Diameter { get; init; }
    public int Thickness { get; init; }
    public float StartPercent { get; init; }
    public int Sweep { get; init; }
    public bool Round { get; init; }
    public bool Outline { get; init; }
}

public sealed record ThemeChart : ThemeElement
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int Step { get; init; }
    public int Line { get; init; }
    public int Border { get; init; }
    public Color LineColor { get; init; }
    public Color FillColor { get; init; }
    public Color BorderColor { get; init; }
    public bool ToRight { get; init; }
    public float Max { get; init; }
}

/// <summary>
/// Reads L-Connect ".template" files. They are .NET BinaryFormatter streams, which can run code when deserialised,
/// so only the plain records are decoded here and no type named by the file is ever created.
/// </summary>
public sealed record ThemeFile(string Name, int Width, int Height, string? VideoName, byte[]? Background, IReadOnlyList<ThemeElement> Elements)
{
    public const long MaxBytes = 128 << 20;
    public bool IsLandscape => Width > Height;
    public bool HasVideo => VideoName is not null;

    public static ThemeFile Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream, Path.GetFileNameWithoutExtension(path));
    }

    public static ThemeFile Read(Stream stream, string fallbackName)
    {
        if (stream.Length > MaxBytes) throw new IOException("The theme is too large.");
        try
        {
            if (!NrbfDecoder.StartsWithPayloadHeader(stream)) throw new IOException("The file is not an L-Connect theme.");
            var root = new Node((ClassRecord)NrbfDecoder.Decode(stream));
            int width = root.Int("width"), height = root.Int("height");
            if ((width, height) is not ((1920, 480) or (480, 1920) or (480, 480))) throw new IOException($"This theme is for another screen ({width}×{height}).");
            var graphs = root.Items("GraphList").Where(n => !n.Flag("hide")).ToList();
            var video = FileName(root.Text("videoPath")) ?? FileName(root.Text("videoName"))
                ?? graphs.Where(n => n.Type == "GraphAnimation").Select(n => FileName(n.Text("FilePath"))).FirstOrDefault(n => n is not null);
            var name = root.Text("name");
            return new ThemeFile(string.IsNullOrWhiteSpace(name) ? fallbackName : name, width, height, video, root.Image("BgImg"),
                [.. graphs.Select(Element).OfType<ThemeElement>()]);
        }
        catch (Exception e) when (e is not (IOException or OutOfMemoryException)) { throw new IOException("The theme is damaged or uses an unknown format.", e); }
    }

    /// <summary>The files hold paths of their author's PC. Only the last part is useful, or safe.</summary>
    public static string? FileName(string? path)
    {
        var name = path?.Split('\\', '/', ':')[^1].Trim();
        return string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : name;
    }

    private static ThemeElement? Element(Node n)
    {
        var data = n.Child("m_data");
        ThemeElement? element = n.Type switch
        {
            "GraphImage" => n.Image("bitmap") is { } image ? new ThemeImage(image) : null,
            "GraphAnimation" => new ThemeVideo(n.Image("bitmap")),
            "GraphStatuBar" => new ThemeBar
            {
                Direction = n.Int("direction"), Length = n.Int("width"), Thickness = n.Int("height"), Radius = n.Int("radius"), Border = n.Int("lineWidth"),
                FillBack = n.Flag("fillBack"), Blocks = n.Flag("useSubsection"),
            },
            "GraphArchBar" => new ThemeRing
            {
                Diameter = n.Int("diameter"), Thickness = n.Int("archWidth"), StartPercent = n.Float("startPer"), Sweep = n.Int("totalAngel"),
                Round = n.Flag("round"), Outline = n.Flag("HasRingBorder"), Blocks = n.Flag("useBlock"),
            },
            "GraphLine" => new ThemeChart
            {
                Width = n.Int("_width"), Height = n.Int("_height"), Step = n.Int("columnWidth"), Line = n.Int("lineWidth"), Border = n.Int("borderWidth"),
                LineColor = n.Color("LineColor"), FillColor = n.Color("FillColor"), BorderColor = n.Color("BorderColor"),
                ToRight = n.Flag("rollDirection"), Max = n.Float("maxValue"),
            },
            "GraphItem" when n.Child("fontConfig") is { } font => new ThemeText
            {
                Text = data?.Text("_Value") ?? "", Font = font.Text("name") ?? "Arial", Size = font.Int("size"), OriginalSize = font.Int("orgSize"),
                Bold = font.Flag("isBold"), Italic = font.Flag("IsItalic"), Color = font.Color("color"), SecondColor = font.Color("GrColor"),
                Gradient = Math.Clamp(font.Int("GrDirection"), 0, 4), Align = Math.Clamp(font.Child("alignment")?.Int("index") ?? 0, 0, 2), LineHeight = n.Int("LineHeight"),
            },
            _ => null,
        };
        if (element is ThemeGauge gauge)
            element = gauge with
            {
                Reverse = n.Flag("revert"), Gradient = n.Flag("useGradient"), HideBack = n.Flag("trBack"), Block = n.Int("SplitBlockWidth"), Gap = n.Int("SplitBlankWidth"),
                Front = Alpha(n.Color("FrontColor"), n.Int("FrontAlpha")), Back = Alpha(n.Color("BackColor"), n.Int("BackAlpha")), Second = n.Color("GradientColor"),
            };
        return element is null ? null : element with { X = n.Int("posX"), Y = n.Int("posY"), Data = data?.Text("DataName") ?? "", Sub = data?.Text("SubName") ?? "" };
    }

    private static Color Alpha(Color color, int alpha) => Color.FromArgb(alpha is > 0 and < 256 ? alpha : 255, color);

    /// <summary>One object of the file. A missing or odd field reads as zero, false or null.</summary>
    private sealed class Node(ClassRecord record)
    {
        private readonly Dictionary<string, string> names = Names(record);
        public string Type => record.TypeName.Name;

        private static Dictionary<string, string> Names(ClassRecord record)
        {
            var result = new Dictionary<string, string>();
            // A field of the class itself comes before one it inherits with the same name ("Base+field").
            foreach (var member in record.MemberNames.OrderBy(m => m.Contains('+')))
                result.TryAdd(member.Split('+')[^1].Replace("<", "").Replace(">k__BackingField", ""), member);
            return result;
        }

        private object? Raw(string name) => names.TryGetValue(name, out var member) ? record.GetRawValue(member) : null;
        public string? Text(string name) => Raw(name) as string;
        public bool Flag(string name) => Raw(name) is true;
        public float Float(string name) => Raw(name) switch { float f when float.IsFinite(f) => f, double d when double.IsFinite(d) => (float)d, int i => i, _ => 0 };
        public int Int(string name) => (int)Math.Clamp(Raw(name) switch { int i => i, byte b => b, float f when float.IsFinite(f) => f, double d when double.IsFinite(d) => d, _ => 0 }, -100_000, 100_000);
        public Node? Child(string name) => Raw(name) is ClassRecord child ? new Node(child) : null;
        public byte[]? Image(string name) => (Child(name)?.Raw("Data") as SZArrayRecord<byte>)?.GetArray();

        public Color Color(string name)
        {
            if (Child(name) is not { } c) return System.Drawing.Color.Empty;
            var known = c.Raw("knownColor") is short k ? k : (short)0;
            return known > 0 && Enum.IsDefined((KnownColor)known) ? System.Drawing.Color.FromKnownColor((KnownColor)known)
                : c.Raw("value") is long argb ? System.Drawing.Color.FromArgb((int)argb) : System.Drawing.Color.Empty;
        }

        public IEnumerable<Node> Items(string name)
        {
            if (Child(name)?.Child("items") is not { } list || list.Raw("_items") is not SZArrayRecord<SerializationRecord> items) return [];
            return ((IEnumerable)items.GetArray()).OfType<ClassRecord>().Take(list.Int("_size")).Select(r => new Node(r));
        }
    }
}
