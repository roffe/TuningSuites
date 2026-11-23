using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Bosch
{
    public enum A2lType { UByte, SByte, UWord, SWord, ULong, SLong, Float32 }

    /// <summary>A COMPU_METHOD: physical = raw × Factor + Offset where Linear, the TAB_VERB texts by raw value.</summary>
    public sealed record A2lConversion(string Name, string Unit, double Factor, double Offset, bool Linear, IReadOnlyDictionary<long, string> Verbal)
    {
        public static readonly A2lConversion Identity = new("", "", 1, 0, true, null);

        /// <summary>Raw where the conversion isn't linear (the inverse time delays).</summary>
        public double Physical(long raw) => Linear ? raw * Factor + Offset : raw;
    }

    /// <summary>An AXIS_DESCR: the measured input, its conversion, the most points, the AXIS_PTS of a COM_AXIS, a FIX_AXIS' raw points.</summary>
    public sealed record A2lAxis(string Input, A2lConversion Conversion, int MaxPoints, string AxisPtsRef, IReadOnlyList<long> Fixed = null);

    /// <summary>A RECORD_LAYOUT entry: what sits at the position, its type, FNC_VALUES stored column by column.</summary>
    public sealed record A2lLayoutItem(string Item, int Position, A2lType Type, bool ColumnDir);

    public sealed record A2lCharacteristic(string Name, string Description, string Kind, long Address, string Layout, A2lConversion Conversion,
        int Number, IReadOnlyList<A2lAxis> Axes, string Function, string FunctionDescription);

    public sealed record A2lAxisPts(string Name, long Address, string Layout, A2lConversion Conversion, int MaxPoints, string Input);

    /// <summary>Count values of a type from a file offset.</summary>
    public sealed record A2lArray(int At, int Count, A2lType Type)
    {
        public int Bytes => Count * A2lFile.Size(Type);
    }

    /// <summary>Where a characteristic's values and inline or shared axes sit in a binary.</summary>
    public sealed record A2lPlacement(A2lArray Values, A2lArray X, A2lArray Y, bool ColumnDir);

    /// <summary>
    /// An ASAP2 1.3 definition as Bosch EDC16 A2Ls write it: characteristics (VALUE, VAL_BLK, ASCII, CURVE, MAP) with axes inside
    /// their record (NO_AXIS_PTS, AXIS_PTS, FNC_VALUES) or shared AXIS_PTS, RAT_FUNC / TAB_VERB conversions, FUNCTION groups.
    /// ponytail: the record layout entries EDC16C9's A2L uses; others (RESERVED, SRC_ADDR, FIX_AXIS) leave a characteristic out.
    /// </summary>
    public sealed class A2lFile
    {
        public string FileName { get; private init; }
        public string Project { get; private init; }
        public IReadOnlyList<A2lCharacteristic> Characteristics { get; private init; }
        public IReadOnlyDictionary<string, A2lAxisPts> AxisPts { get; private init; }
        public IReadOnlyDictionary<string, IReadOnlyList<A2lLayoutItem>> Layouts { get; private init; }
        private Dictionary<A2lType, int> m_alignment;

        public static A2lFile Load(string fileName) => Parse(File.ReadAllText(fileName, Encoding.Latin1), fileName);

        public static int Size(A2lType t) => t switch { A2lType.UByte or A2lType.SByte => 1, A2lType.UWord or A2lType.SWord => 2, _ => 4 };

        public static bool Signed(A2lType t) => t is A2lType.SByte or A2lType.SWord or A2lType.SLong;

        public static long ReadRaw(byte[] data, int at, A2lType t) => t switch
        {
            A2lType.UByte => data[at],
            A2lType.SByte => (sbyte)data[at],
            A2lType.UWord => data[at] << 8 | data[at + 1],
            A2lType.SWord => (short)(data[at] << 8 | data[at + 1]),
            A2lType.SLong => (int)Be32(data, at),
            _ => Be32(data, at),
        };

        private static uint Be32(byte[] d, int at) => (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]);

        /// <summary>The characteristic's values and axes in data (flash from flashStart); null when its counts don't fit the definition.</summary>
        public A2lPlacement Place(A2lCharacteristic c, byte[] data, long flashStart)
        {
            if (!Layouts.TryGetValue(c.Layout, out var items)) return null;
            long pos = c.Address - flashStart;
            int nx = 0, ny = 0;
            A2lArray x = c.Axes.Count > 0 ? Shared(c.Axes[0], data, flashStart) : null, y = c.Axes.Count > 1 ? Shared(c.Axes[1], data, flashStart) : null;
            if (x != null) nx = x.Count;
            else if (c.Axes.Count > 0 && c.Axes[0].Fixed is { } fx) nx = fx.Count;
            if (y != null) ny = y.Count;
            else if (c.Axes.Count > 1 && c.Axes[1].Fixed is { } fy) ny = fy.Count;
            A2lArray values = null;
            bool columnDir = true;
            foreach (A2lLayoutItem item in items)
            {
                int size = Size(item.Type);
                int align = m_alignment.GetValueOrDefault(item.Type, 1);
                pos = (pos + align - 1) / align * align;
                if (pos < 0 || pos + size > data.Length) return null;
                switch (item.Item)
                {
                    case "NO_AXIS_PTS_X": nx = (int)ReadRaw(data, (int)pos, item.Type); pos += size; break;
                    case "NO_AXIS_PTS_Y": ny = (int)ReadRaw(data, (int)pos, item.Type); pos += size; break;
                    case "AXIS_PTS_X":
                        if (!Fits(nx, c, 0)) return null;
                        x = new((int)pos, nx, item.Type);
                        pos += (long)nx * size;
                        break;
                    case "AXIS_PTS_Y":
                        if (!Fits(ny, c, 1)) return null;
                        y = new((int)pos, ny, item.Type);
                        pos += (long)ny * size;
                        break;
                    case "FNC_VALUES":
                        int count = c.Kind switch { "VALUE" => 1, "CURVE" => nx, "MAP" => nx * ny, _ => Math.Max(c.Number, 1) };
                        values = new((int)pos, count, item.Type);
                        columnDir = item.ColumnDir;
                        pos += (long)count * size;
                        break;
                }
            }
            if (values == null || values.At + values.Bytes > data.Length) return null;
            if (c.Kind == "CURVE" && !(Fits(nx, c, 0) && (x != null || c.Axes[0].Fixed != null))) return null;
            if (c.Kind == "MAP" && !(Fits(nx, c, 0) && Fits(ny, c, 1) && (x != null || c.Axes[0].Fixed != null) && (y != null || c.Axes[1].Fixed != null))) return null;
            return new(values, x, y, columnDir);
        }

        /// <summary>Its axis counts are in the data (NO_AXIS_PTS in its record or its shared axis'), so placing it checks the data.</summary>
        public bool CountsStored(A2lCharacteristic c) =>
            Layouts.TryGetValue(c.Layout, out var items) && items.Any(i => i.Item.StartsWith("NO_AXIS_PTS"))
            || c.Axes.Any(a => a.AxisPtsRef != null && AxisPts.TryGetValue(a.AxisPtsRef, out var pts)
                && Layouts.TryGetValue(pts.Layout, out var shared) && shared.Any(i => i.Item.StartsWith("NO_AXIS_PTS")));

        private static bool Fits(int n, A2lCharacteristic c, int axis) => c.Axes.Count > axis && n >= 1 && n <= c.Axes[axis].MaxPoints;

        // a COM_AXIS' points: its AXIS_PTS record's own count and points
        private A2lArray Shared(A2lAxis axis, byte[] data, long flashStart)
        {
            if (axis.AxisPtsRef == null || !AxisPts.TryGetValue(axis.AxisPtsRef, out A2lAxisPts pts) || !Layouts.TryGetValue(pts.Layout, out var items)) return null;
            long pos = pts.Address - flashStart;
            int n = 0;
            foreach (A2lLayoutItem item in items)
            {
                int size = Size(item.Type);
                if (pos < 0 || pos + size > data.Length) return null;
                if (item.Item == "NO_AXIS_PTS_X") { n = (int)ReadRaw(data, (int)pos, item.Type); pos += size; }
                else if (item.Item == "AXIS_PTS_X")
                    return n >= 1 && n <= pts.MaxPoints && pos + (long)n * size <= data.Length ? new((int)pos, n, item.Type) : null;
            }
            return null;
        }

        // ---- parsing ----

        private readonly record struct Token(string Text, bool Quoted);

        private sealed class Node
        {
            public string Type;
            public readonly List<Token> Args = [];
            public readonly List<Node> Children = [];

            public IEnumerable<Node> All(string type)
            {
                foreach (Node c in Children)
                {
                    if (c.Type == type) yield return c;
                    foreach (Node d in c.All(type)) yield return d;
                }
            }

            public string Arg(int i) => i < Args.Count ? Args[i].Text : "";

            // a keyword's first value after the fixed arguments
            public int Find(string keyword, int from)
            {
                for (int i = from; i < Args.Count - 1; i++)
                    if (!Args[i].Quoted && Args[i].Text == keyword) return i;
                return -1;
            }
        }

        internal static A2lFile Parse(string text, string fileName)
        {
            Node root = Tree(Tokenize(text));

            var verbal = new Dictionary<string, Dictionary<long, string>>();
            foreach (Node n in root.All("COMPU_VTAB"))
            {
                var table = new Dictionary<long, string>();
                int count = (int)Int(n.Arg(3));
                for (int i = 0; i < count && 5 + 2 * i < n.Args.Count; i++) table[Int(n.Arg(4 + 2 * i))] = n.Arg(5 + 2 * i);
                verbal[n.Arg(0)] = table;
            }

            var conversions = new Dictionary<string, A2lConversion>();
            foreach (Node n in root.All("COMPU_METHOD"))
            {
                string name = n.Arg(0), unit = n.Arg(4);
                A2lConversion conv = new(name, unit, 1, 0, true, null);
                switch (n.Arg(2))
                {
                    case "RAT_FUNC" when n.Find("COEFFS", 5) is var i and >= 0:
                        double[] k = [.. Enumerable.Range(1, 6).Select(j => Num(n.Arg(i + j)))];
                        // internal = (a·x² + b·x + c) / (d·x² + e·x + f): linear when a = d = e = 0
                        conv = k[0] == 0 && k[3] == 0 && k[4] == 0 && k[1] != 0 && k[5] != 0
                            ? conv with { Factor = k[5] / k[1], Offset = -k[2] / k[1] }
                            : conv with { Linear = false };
                        break;
                    case "LINEAR" when n.Find("COEFFS_LINEAR", 5) is var i and >= 0:
                        conv = conv with { Factor = Num(n.Arg(i + 1)), Offset = Num(n.Arg(i + 2)) };
                        break;
                    case "TAB_VERB" when n.Find("COMPU_TAB_REF", 5) is var i and >= 0:
                        conv = conv with { Verbal = verbal.GetValueOrDefault(n.Arg(i + 1)) };
                        break;
                }
                conversions[name] = conv;
            }
            A2lConversion Conversion(string name) => conversions.GetValueOrDefault(name) ?? A2lConversion.Identity;

            var layouts = new Dictionary<string, IReadOnlyList<A2lLayoutItem>>();
            foreach (Node n in root.All("RECORD_LAYOUT"))
            {
                var items = new List<A2lLayoutItem>();
                bool known = true;
                for (int i = 1; i < n.Args.Count && known; i++)
                {
                    string item = n.Arg(i);
                    if (item is "FNC_VALUES" or "AXIS_PTS_X" or "AXIS_PTS_Y" or "NO_AXIS_PTS_X" or "NO_AXIS_PTS_Y" && Type(n.Arg(i + 2)) is { } type)
                    {
                        items.Add(new(item, (int)Int(n.Arg(i + 1)), type, item == "FNC_VALUES" && n.Arg(i + 3) != "ROW_DIR"));
                        i += 2;
                    }
                    else known = item is "INDEX_INCR" or "DIRECT" or "COLUMN_DIR" or "ROW_DIR";
                }
                if (known) layouts[n.Arg(0)] = [.. items.OrderBy(it => it.Position)];
            }

            var functions = new Dictionary<string, (string name, string description)>();
            foreach (string list in new[] { "DEF_CHARACTERISTIC", "REF_CHARACTERISTIC" })
                foreach (Node f in root.All("FUNCTION"))
                    foreach (Node d in f.Children.Where(c => c.Type == list))
                        foreach (Token t in d.Args)
                            functions.TryAdd(t.Text, (f.Arg(0), f.Arg(1)));

            var characteristics = new List<A2lCharacteristic>();
            foreach (Node n in root.All("CHARACTERISTIC"))
            {
                int number = n.Find("NUMBER", 9) is var i and >= 0 ? (int)Int(n.Arg(i + 1)) : 0;
                var axes = n.Children.Where(c => c.Type == "AXIS_DESCR").Select(a =>
                    new A2lAxis(a.Arg(1), Conversion(a.Arg(2)), (int)Int(a.Arg(3)), a.Find("AXIS_PTS_REF", 6) is var r and >= 0 ? a.Arg(r + 1) : null,
                        a.Arg(0) == "FIX_AXIS" ? FixedAxis(a) : null)).ToList();
                var (fn, fnDescription) = functions.GetValueOrDefault(n.Arg(0));
                characteristics.Add(new(n.Arg(0), n.Arg(1), n.Arg(2), Int(n.Arg(3)), n.Arg(4), Conversion(n.Arg(6)), number, axes, fn, fnDescription));
            }

            var axisPts = new Dictionary<string, A2lAxisPts>();
            foreach (Node n in root.All("AXIS_PTS"))
                axisPts[n.Arg(0)] = new(n.Arg(0), Int(n.Arg(2)), n.Arg(4), Conversion(n.Arg(6)), (int)Int(n.Arg(7)), n.Arg(3));

            var alignment = new Dictionary<A2lType, int>();
            foreach (Node n in root.All("MOD_COMMON"))
                foreach (var (keyword, types) in new (string, A2lType[])[]
                {
                    ("ALIGNMENT_BYTE", [A2lType.UByte, A2lType.SByte]), ("ALIGNMENT_WORD", [A2lType.UWord, A2lType.SWord]),
                    ("ALIGNMENT_LONG", [A2lType.ULong, A2lType.SLong]), ("ALIGNMENT_FLOAT32_IEEE", [A2lType.Float32]),
                })
                    if (n.Find(keyword, 1) is var i and >= 0)
                        foreach (A2lType t in types) alignment[t] = Math.Max(1, (int)Int(n.Arg(i + 1)));

            return new A2lFile
            {
                FileName = fileName,
                Project = root.All("PROJECT").FirstOrDefault()?.Arg(0) ?? "",
                Characteristics = characteristics,
                AxisPts = axisPts,
                Layouts = layouts,
                m_alignment = alignment,
            };
        }

        // FIX_AXIS_PAR offset shift count: offset + i·2^shift; FIX_AXIS_PAR_DIST offset distance count; FIX_AXIS_PAR_LIST the points
        private static IReadOnlyList<long> FixedAxis(Node a)
        {
            if (a.Find("FIX_AXIS_PAR", 6) is var p and >= 0)
                return [.. Enumerable.Range(0, (int)Int(a.Arg(p + 3))).Select(i => Int(a.Arg(p + 1)) + ((long)i << (int)Int(a.Arg(p + 2))))];
            if (a.Find("FIX_AXIS_PAR_DIST", 6) is var d and >= 0)
                return [.. Enumerable.Range(0, (int)Int(a.Arg(d + 3))).Select(i => Int(a.Arg(d + 1)) + i * Int(a.Arg(d + 2)))];
            if (a.Children.FirstOrDefault(c => c.Type == "FIX_AXIS_PAR_LIST") is { } list)
                return [.. list.Args.Select(t => Int(t.Text))];
            return null;
        }

        private static A2lType? Type(string s) => s switch
        {
            "UBYTE" => A2lType.UByte, "SBYTE" => A2lType.SByte, "UWORD" => A2lType.UWord, "SWORD" => A2lType.SWord,
            "ULONG" => A2lType.ULong, "SLONG" => A2lType.SLong, "FLOAT32_IEEE" => A2lType.Float32, _ => null,
        };

        private static long Int(string s) =>
            s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(s[2..], 16) : (long)Num(s);

        private static double Num(string s) =>
            s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(s[2..], 16)
            : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

        private static List<Token> Tokenize(string s)
        {
            var tokens = new List<Token>(s.Length / 8);
            var sb = new StringBuilder();
            int i = 0, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = e < 0 ? n : e + 2;
                    continue;
                }
                if (c == '/' && i + 1 < n && s[i + 1] == '/')
                {
                    int e = s.IndexOf('\n', i);
                    i = e < 0 ? n : e + 1;
                    continue;
                }
                if (c == '"')
                {
                    sb.Clear();
                    // a quote inside is "" or \"
                    for (i++; i < n && (s[i] != '"' || i + 1 < n && s[i + 1] == '"'); i++)
                    {
                        if (s[i] is '\\' or '"' && i + 1 < n) i++;
                        sb.Append(s[i]);
                    }
                    i++;
                    tokens.Add(new(sb.ToString(), true));
                    continue;
                }
                int start = i;
                while (i < n && !char.IsWhiteSpace(s[i]) && s[i] != '"') i++;
                tokens.Add(new(s[start..i], false));
            }
            return tokens;
        }

        private static Node Tree(List<Token> tokens)
        {
            var root = new Node { Type = "" };
            var stack = new Stack<Node>();
            stack.Push(root);
            for (int i = 0; i < tokens.Count; i++)
            {
                Token t = tokens[i];
                if (!t.Quoted && t.Text == "/begin" && i + 1 < tokens.Count)
                {
                    var node = new Node { Type = tokens[++i].Text };
                    stack.Peek().Children.Add(node);
                    stack.Push(node);
                }
                else if (!t.Quoted && t.Text == "/end" && i + 1 < tokens.Count)
                {
                    i++;
                    if (stack.Count > 1) stack.Pop();
                }
                else stack.Peek().Args.Add(t);
            }
            return root;
        }
    }
}
