using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

/// <summary>
/// Converts a Source 2 viewmodel/binocular style glTF animation (the GLB exported by
/// Source2Viewer) back into the SMD layout used by this tool: an armature/viewmodel
/// animation, a weapon-part animation, and a rest-pose model combining both skeletons.
/// </summary>
public static class SmdGlbConverter
{
    const double PI = Math.PI;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    class GltfNode
    {
        public int Index;
        public string Name = "";
        public int Parent = -1;
        public List<int> Children = new List<int>();
        public double[] T = new double[] { 0, 0, 0 };
        public double[] R = new double[] { 0, 0, 0, 1 };
        public double[] S = new double[] { 1, 1, 1 };
    }

    class Channel
    {
        public int Node;
        public string Path;
        public string Interpolation = "LINEAR";
        public double[] Times;
        public double[] Values;
        public int Components;
    }

    class GltfAsset
    {
        public Dictionary<string, object> Root;
        public byte[] Bytes;
        public int BinOffset;
        public List<GltfNode> Nodes = new List<GltfNode>();
        public object[] Accessors;
        public object[] BufferViews;
        public List<List<int>> Skins = new List<List<int>>();
        public List<Channel> Channels = new List<Channel>();
        public string AnimationName = "";
        public double Duration;

        public static GltfAsset Load(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67)
                throw new InvalidDataException("不是有效的 GLB v2 文件。");
            if (BitConverter.ToUInt32(bytes, 4) != 2)
                throw new InvalidDataException("只支持 GLB v2。");
            int offset = 12;
            string json = null;
            int binOffset = -1;
            while (offset + 8 <= bytes.Length)
            {
                int length = BitConverter.ToInt32(bytes, offset);
                uint type = BitConverter.ToUInt32(bytes, offset + 4);
                int data = offset + 8;
                if (data + length > bytes.Length) throw new InvalidDataException("GLB 数据块损坏。");
                if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(bytes, data, length);
                else if (type == 0x004E4942) binOffset = data;
                offset = data + length;
            }
            if (json == null || binOffset < 0) throw new InvalidDataException("GLB 缺少 JSON 或 BIN 数据块。");

            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            var a = new GltfAsset();
            a.Bytes = bytes;
            a.BinOffset = binOffset;
            a.Root = (Dictionary<string, object>)ser.DeserializeObject(json);
            if (!a.Root.ContainsKey("nodes")) throw new InvalidDataException("GLB 没有节点。");
            a.Accessors = (object[])a.Root["accessors"];
            a.BufferViews = (object[])a.Root["bufferViews"];

            var rawNodes = (object[])a.Root["nodes"];
            for (int i = 0; i < rawNodes.Length; i++)
            {
                var d = (Dictionary<string, object>)rawNodes[i];
                var n = new GltfNode();
                n.Index = i;
                if (d.ContainsKey("name")) n.Name = Convert.ToString(d["name"]);
                if (d.ContainsKey("translation")) n.T = Arr(d["translation"], 3);
                if (d.ContainsKey("rotation")) n.R = Arr(d["rotation"], 4);
                if (d.ContainsKey("scale")) n.S = Arr(d["scale"], 3);
                if (d.ContainsKey("children")) foreach (object c in (object[])d["children"]) n.Children.Add(Int(c));
                a.Nodes.Add(n);
            }
            foreach (var n in a.Nodes) foreach (int c in n.Children) a.Nodes[c].Parent = n.Index;

            if (a.Root.ContainsKey("skins"))
            {
                foreach (object so in (object[])a.Root["skins"])
                {
                    var sd = (Dictionary<string, object>)so;
                    var joints = new List<int>();
                    if (sd.ContainsKey("joints")) foreach (object j in (object[])sd["joints"]) joints.Add(Int(j));
                    a.Skins.Add(joints);
                }
            }
            if (a.Root.ContainsKey("animations") && ((object[])a.Root["animations"]).Length > 0)
            {
                var anim = (Dictionary<string, object>)((object[])a.Root["animations"])[0];
                if (anim.ContainsKey("name")) a.AnimationName = Convert.ToString(anim["name"]);
                var samplers = (object[])anim["samplers"];
                foreach (object co in (object[])anim["channels"])
                {
                    var cd = (Dictionary<string, object>)co;
                    var tgt = (Dictionary<string, object>)cd["target"];
                    if (!tgt.ContainsKey("node")) continue;
                    var sm = (Dictionary<string, object>)samplers[Int(cd["sampler"])];
                    var ch = new Channel();
                    ch.Node = Int(tgt["node"]);
                    ch.Path = Convert.ToString(tgt["path"]);
                    if (sm.ContainsKey("interpolation")) ch.Interpolation = Convert.ToString(sm["interpolation"]);
                    ch.Times = a.ReadAccessor(Int(sm["input"]));
                    ch.Values = a.ReadAccessor(Int(sm["output"]));
                    ch.Components = ch.Path == "rotation" ? 4 : (ch.Path == "scale" || ch.Path == "translation" ? 3 : 1);
                    int stride = ch.Interpolation == "CUBICSPLINE" ? 3 : 1;
                    if (ch.Times.Length == 0 || ch.Values.Length < ch.Times.Length * ch.Components * stride)
                        throw new InvalidDataException("动画通道数据长度不正确：" + a.Nodes[ch.Node].Name + " / " + ch.Path);
                    if (ch.Times.Length > 0)
                    {
                        double last = ch.Times[ch.Times.Length - 1];
                        if (last > a.Duration) a.Duration = last;
                    }
                    a.Channels.Add(ch);
                }
            }
            return a;
        }

        public double[] ReadAccessor(int index)
        {
            var acc = (Dictionary<string, object>)Accessors[index];
            if (!acc.ContainsKey("bufferView")) return new double[0];
            var bv = (Dictionary<string, object>)BufferViews[Int(acc["bufferView"])];
            string type = Convert.ToString(acc["type"]);
            int comp = type == "SCALAR" ? 1 : type == "VEC2" ? 2 : type == "VEC3" ? 3 : type == "VEC4" ? 4 : type == "MAT2" ? 4 : type == "MAT3" ? 9 : 16;
            int ct = Int(acc["componentType"]);
            int size = ct == 5120 || ct == 5121 ? 1 : ct == 5122 || ct == 5123 ? 2 : 4;
            bool normalized = acc.ContainsKey("normalized") && Convert.ToBoolean(acc["normalized"]);
            int count = Int(acc["count"]);
            int bo = bv.ContainsKey("byteOffset") ? Int(bv["byteOffset"]) : 0;
            if (acc.ContainsKey("byteOffset")) bo += Int(acc["byteOffset"]);
            int stride = bv.ContainsKey("byteStride") ? Int(bv["byteStride"]) : comp * size;
            var r = new double[count * comp];
            for (int i = 0; i < count; i++)
            {
                for (int c = 0; c < comp; c++)
                {
                    int off = BinOffset + bo + i * stride + c * size;
                    double v;
                    if (ct == 5126) v = BitConverter.ToSingle(Bytes, off);
                    else if (ct == 5125) v = BitConverter.ToUInt32(Bytes, off);
                    else if (ct == 5123) v = BitConverter.ToUInt16(Bytes, off);
                    else if (ct == 5122) v = BitConverter.ToInt16(Bytes, off);
                    else if (ct == 5121) v = Bytes[off];
                    else if (ct == 5120) v = (sbyte)Bytes[off];
                    else throw new InvalidDataException("不支持的 accessor componentType: " + ct);
                    if (normalized)
                    {
                        if (ct == 5121) v /= 255.0;
                        else if (ct == 5120) v = Math.Max(-1.0, v / 127.0);
                        else if (ct == 5123) v /= 65535.0;
                        else if (ct == 5122) v = Math.Max(-1.0, v / 32767.0);
                    }
                    r[i * comp + c] = v;
                }
            }
            return r;
        }
    }

    class SmdBone
    {
        public string Name;
        public int Parent;
        public double[] P;
        public double[] R;
    }

    static int Int(object o) { return Convert.ToInt32(o, Inv); }
    static double D(object o) { return Convert.ToDouble(o, Inv); }
    static double[] Arr(object o, int n)
    {
        var a = (object[])o; var r = new double[n];
        for (int i = 0; i < n && i < a.Length; i++) r[i] = D(a[i]);
        return r;
    }

    static double[] NormalizeQuat(double[] q)
    {
        double n = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
        if (n < 1e-20) return new double[] { 0, 0, 0, 1 };
        return new double[] { q[0] / n, q[1] / n, q[2] / n, q[3] / n };
    }

    static double[,] QuatMatrix(double[] q)
    {
        q = NormalizeQuat(q);
        double x = q[0], y = q[1], z = q[2], w = q[3];
        return new double[,] {
            { 1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w) },
            { 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w) },
            { 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y) } };
    }

    // SMD/Blender XYZ Euler: R = Rz(rz) * Ry(ry) * Rx(rx).
    static double[] CanonicalEuler(double[] q)
    {
        double[,] R = QuatMatrix(q);
        double sy = -R[2, 0];
        if (sy > 1.0) sy = 1.0; else if (sy < -1.0) sy = -1.0;
        double ry, rx, rz;
        if (Math.Abs(sy) < 0.99999995)
        {
            ry = Math.Asin(sy);
            rx = Math.Atan2(R[2, 1], R[2, 2]);
            rz = Math.Atan2(R[1, 0], R[0, 0]);
        }
        else
        {
            ry = sy >= 0 ? PI / 2 : -PI / 2;
            rx = 0;
            rz = Math.Atan2(-R[0, 1], R[1, 1]);
        }
        return new double[] { rx, ry, rz };
    }

    static double Wrap(double v)
    {
        while (v > PI) v -= 2 * PI;
        while (v <= -PI) v += 2 * PI;
        return v;
    }

    static double[] NormalizeAngle(double[] e)
    {
        return new double[] { Wrap(e[0]), Wrap(e[1]), Wrap(e[2]) };
    }

    static double[] AlternateEuler(double[] e)
    {
        return NormalizeAngle(new double[] { e[0] + PI, PI - e[1], e[2] + PI });
    }

    static double EulerDistance(double[] a, double[] b)
    {
        double drx = Wrap(a[0] - b[0]);
        double dry = Wrap(a[1] - b[1]);
        double drz = Wrap(a[2] - b[2]);
        return drx * drx + dry * dry + drz * drz;
    }

    static bool IsRootConventionName(string name)
    {
        return string.Equals(name, "root_motion", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsWeaponConventionName(string name)
    {
        return string.Equals(name, "weapon", StringComparison.OrdinalIgnoreCase);
    }

    static double[] RelaxRestEuler(double[] q, string name)
    {
        if (IsRootConventionName(name)) return new double[] { 0, 0, -PI / 2 };
        double[] e = NormalizeAngle(CanonicalEuler(q));
        // Keep the principal branch for ordinary finger joints.  Only large X
        // rotations use the equivalent branch with a smaller twist angle.
        if (Math.Abs(e[0]) > 2.0)
        {
            double[] alt = AlternateEuler(e);
            if (Math.Abs(alt[0]) < Math.Abs(e[0])) e = alt;
        }
        return e;
    }

    static double[] SampleChannel(Channel ch, double t)
    {
        int comp = ch.Components;
        double[] times = ch.Times;
        int n = times.Length;
        int stride = ch.Interpolation == "CUBICSPLINE" ? 3 : 1;
        Func<int, double[]> at = delegate(int i)
        {
            var r = new double[comp];
            int off = (i * stride + (stride == 3 ? 1 : 0)) * comp;
            Array.Copy(ch.Values, off, r, 0, comp);
            return r;
        };
        if (n == 1 || t <= times[0]) return at(0);
        if (t >= times[n - 1]) return at(n - 1);
        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (times[mid] <= t) lo = mid; else hi = mid;
        }
        double[] a = at(lo);
        if (ch.Interpolation == "STEP") return a;
        double[] b = at(hi);
        double u = (t - times[lo]) / (times[hi] - times[lo]);
        if (ch.Path == "rotation") return Slerp(a, b, u);
        for (int i = 0; i < comp; i++) a[i] = a[i] + (b[i] - a[i]) * u;
        return a;
    }

    static double[] Slerp(double[] a, double[] b, double u)
    {
        double dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3];
        if (dot < 0) { for (int i = 0; i < 4; i++) b[i] = -b[i]; dot = -dot; }
        double[] r = new double[4];
        if (dot > 0.9995)
        {
            for (int i = 0; i < 4; i++) r[i] = a[i] + (b[i] - a[i]) * u;
            return NormalizeQuat(r);
        }
        double th0 = Math.Acos(Math.Max(-1.0, Math.Min(1.0, dot)));
        double th = th0 * u;
        double w1 = Math.Sin(th) / Math.Sin(th0);
        double w0 = Math.Cos(th) - dot * w1;
        for (int i = 0; i < 4; i++) r[i] = a[i] * w0 + b[i] * w1;
        return NormalizeQuat(r);
    }

    static string F(double v)
    {
        if (Math.Abs(v) < 5e-7) return "0.000000";
        double r = Math.Round(v, 6, MidpointRounding.AwayFromZero);
        if (r == 0.0) return "0.000000";
        return r.ToString("0.000000", Inv);
    }

    static string BoneLine(int index, double[] p, double[] r)
    {
        return index.ToString(Inv) + "  " + F(p[0]) + " " + F(p[1]) + " " + F(p[2]) + "  " + F(r[0]) + " " + F(r[1]) + " " + F(r[2]);
    }

    static string SafeFileStem(string s)
    {
        if (String.IsNullOrEmpty(s)) return "animation";
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' || Char.IsWhiteSpace(c))
            {
                if (sb.Length == 0 || sb[sb.Length - 1] != '_') sb.Append('_');
            }
            else sb.Append(c);
        }
        string r = sb.ToString().Trim('_');
        return r.Length == 0 ? "animation" : r;
    }

    static void WriteNodesAndHeader(StringBuilder sb, List<SmdBone> bones)
    {
        sb.AppendLine("version 1");
        sb.AppendLine("nodes");
        for (int i = 0; i < bones.Count; i++)
            sb.AppendLine(i.ToString(Inv) + " \"" + bones[i].Name + "\" " + bones[i].Parent.ToString(Inv));
        sb.AppendLine("end");
        sb.AppendLine("skeleton");
    }

    static void WriteRestAndTriangles(StringBuilder sb, List<SmdBone> bones)
    {
        WriteNodesAndHeader(sb, bones);
        sb.AppendLine("time 0");
        sb.AppendLine(BoneLine(0, new double[] { 0, 0, 0 }, new double[] { 0, 0, 0 }));
        for (int i = 1; i < bones.Count; i++) sb.AppendLine(BoneLine(i, bones[i].P, bones[i].R));
        // SMD 的 skeleton 帧块必须以 end 结束；缺少它时 Blender 会把后面的
        // triangles/no_material 当成帧数据，报 values[3] IndexError。
        sb.AppendLine("end");
        sb.AppendLine("triangles");
        // Blender's default 1 m cube, as used by the reference SMD rest-pose template.
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 -1.000000 -1.000000  -1.000000 0.000000 0.000000  0.375000 0.000000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 1.000000 1.000000  -1.000000 0.000000 0.000000  0.625000 0.250000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 1.000000 -1.000000  -1.000000 0.000000 0.000000  0.375000 0.250000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 1.000000 -1.000000  0.000000 1.000000 0.000000  0.375000 0.250000 1 0 1.000000");
        sb.AppendLine("0  1.000000 1.000000 1.000000  0.000000 1.000000 0.000000  0.625000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 1.000000 -1.000000  0.000000 1.000000 0.000000  0.375000 0.500000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 1.000000 -1.000000  1.000000 0.000000 0.000000  0.375000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 1.000000  1.000000 0.000000 0.000000  0.625000 0.750000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 -1.000000  1.000000 0.000000 0.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 -1.000000 -1.000000  0.000000 -1.000000 0.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 1.000000  0.000000 -1.000000 0.000000  0.625000 1.000000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 -1.000000  0.000000 -1.000000 0.000000  0.375000 1.000000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 1.000000 -1.000000  0.000000 0.000000 -1.000000  0.125000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 -1.000000  0.000000 0.000000 -1.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 -1.000000  0.000000 0.000000 -1.000000  0.125000 0.750000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 1.000000 1.000000  0.000000 0.000000 1.000000  0.625000 0.500000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 1.000000  0.000000 0.000000 1.000000  0.875000 0.750000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 1.000000  0.000000 0.000000 1.000000  0.625000 0.750000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 -1.000000 -1.000000  -1.000000 0.000000 0.000000  0.375000 0.000000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 1.000000  -1.000000 0.000000 0.000000  0.625000 0.000000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 1.000000 1.000000  -1.000000 0.000000 0.000000  0.625000 0.250000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 1.000000 -1.000000  0.000000 1.000000 0.000000  0.375000 0.250000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 1.000000 1.000000  0.000000 1.000000 0.000000  0.375000 0.250000 1 0 1.000000");
        sb.AppendLine("0  1.000000 1.000000 1.000000  0.000000 1.000000 0.000000  0.625000 0.500000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 1.000000 -1.000000  1.000000 0.000000 0.000000  0.375000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 1.000000 1.000000  1.000000 0.000000 0.000000  0.625000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 1.000000  1.000000 0.000000 0.000000  0.625000 0.750000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 -1.000000 -1.000000  0.000000 -1.000000 0.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 1.000000  0.000000 -1.000000 0.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 1.000000  0.000000 -1.000000 0.000000  0.625000 1.000000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  -1.000000 1.000000 -1.000000  0.000000 0.000000 -1.000000  0.125000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 1.000000 -1.000000  0.000000 0.000000 -1.000000  0.375000 0.500000 1 0 1.000000");
        sb.AppendLine("0  1.000000 -1.000000 -1.000000  0.000000 0.000000 -1.000000  0.375000 0.750000 1 0 1.000000");
        sb.AppendLine("no_material");
        sb.AppendLine("0  1.000000 1.000000 1.000000  0.000000 0.000000 1.000000  0.625000 0.500000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 1.000000 1.000000  0.000000 0.000000 1.000000  0.875000 0.500000 1 0 1.000000");
        sb.AppendLine("0  -1.000000 -1.000000 1.000000  0.000000 0.000000 1.000000  0.875000 0.750000 1 0 1.000000");
        sb.AppendLine("end");
    }

    class Group
    {
        public List<int> Original = new List<int>();
        public List<SmdBone> Bones = new List<SmdBone>();
        public Dictionary<int, int> Map = new Dictionary<int, int>();
    }

    static Group BuildGroup(GltfAsset a, List<int> joints, bool weapon)
    {
        var g = new Group();
        foreach (int j in joints) if (!g.Map.ContainsKey(j)) { g.Map[j] = g.Original.Count; g.Original.Add(j); }
        var none = new SmdBone(); none.Name = "blender_implicit"; none.Parent = -1; none.P = new double[3]; none.R = new double[3];
        g.Bones.Add(none);
        for (int i = 0; i < g.Original.Count; i++)
        {
            int src = g.Original[i];
            var n = a.Nodes[src];
            var b = new SmdBone();
            b.Name = n.Name;
            b.Parent = g.Map.ContainsKey(n.Parent) ? g.Map[n.Parent] + 1 : -1;
            b.P = new double[] { n.T[0], n.T[1], n.T[2] };
            if (weapon && IsWeaponConventionName(n.Name)) b.R = new double[] { 0, 0, -PI / 2 };
            else b.R = RelaxRestEuler(n.R, n.Name);
            g.Bones.Add(b);
        }
        return g;
    }

    static void WriteAnimated(StringBuilder sb, GltfAsset a, Group g, double fps, int frameCount, bool weapon, Action<string> log)
    {
        WriteNodesAndHeader(sb, g.Bones);
        var prev = new Dictionary<int, double[]>();
        // Seed Euler continuity from the rest pose so singular-ish joints start on
        // the same equivalent branch as the rest-pose model.
        foreach (int src in g.Original)
        {
            var restNode = a.Nodes[src];
            if (IsRootConventionName(restNode.Name) || (weapon && IsWeaponConventionName(restNode.Name)))
                prev[src] = new double[] { 0, 0, -PI / 2 };
            else
                prev[src] = RelaxRestEuler(restNode.R, restNode.Name);
        }
        for (int f = 0; f < frameCount; f++)
        {
            double t = f / fps;
            sb.AppendLine("time " + f.ToString(Inv));
            sb.AppendLine("0  0.000000 0.000000 0.000000  0.000000 0.000000 0.000000");
            for (int i = 0; i < g.Original.Count; i++)
            {
                int src = g.Original[i];
                var n = a.Nodes[src];
                double[] T = (double[])n.T.Clone();
                double[] Q = NormalizeQuat((double[])n.R.Clone());
                foreach (Channel ch in a.Channels)
                {
                    if (ch.Node != src) continue;
                    if (ch.Path == "translation") T = SampleChannel(ch, t);
                    else if (ch.Path == "rotation") Q = SampleChannel(ch, t);
                }
                double[] R;
                if (IsRootConventionName(n.Name) || (weapon && IsWeaponConventionName(n.Name)))
                {
                    R = new double[] { 0, 0, -PI / 2 };
                }
                else
                {
                    double[] e = NormalizeAngle(CanonicalEuler(Q));
                    if (prev.ContainsKey(src))
                    {
                        double[] alt = AlternateEuler(e);
                        if (EulerDistance(alt, prev[src]) < EulerDistance(e, prev[src])) e = alt;
                    }
                    R = e;
                }
                prev[src] = R;
                sb.AppendLine(BoneLine(i + 1, T, R));
            }
        }
        sb.AppendLine("end");
    }

    static List<SmdBone> BuildCombined(GltfAsset a, Group view, Group weapon, int weaponRootOriginal, Action<string> log)
    {
        // Reference ordering: implicit, root_motion, wpn, [weapon parts...], then the
        // remaining viewmodel bones. The weapon subtree is inserted under wpn.
        int wpnOriginal = -1;
        foreach (int src in view.Original) if (string.Equals(a.Nodes[src].Name, "wpn", StringComparison.OrdinalIgnoreCase)) { wpnOriginal = src; break; }
        if (wpnOriginal < 0) throw new InvalidDataException("viewmodel 骨架里找不到 wpn 骨骼，无法挂载武器子树。");
        int wpnPos = view.Map[wpnOriginal];
        var order = new List<KeyValuePair<bool, int>>();
        for (int i = 0; i < view.Original.Count; i++)
        {
            order.Add(new KeyValuePair<bool, int>(false, i));
            if (i == wpnPos) foreach (int wi in weapon.Original) order.Add(new KeyValuePair<bool, int>(true, weapon.Map[wi]));
        }
        var combined = new List<SmdBone>();
        var none = new SmdBone(); none.Name = "blender_implicit"; none.Parent = -1; none.P = new double[3]; none.R = new double[3];
        combined.Add(none);
        var map = new Dictionary<string, int>();
        for (int i = 0; i < order.Count; i++) map[(order[i].Key ? "w" : "v") + ":" + order[i].Value] = i + 1;

        for (int i = 0; i < order.Count; i++)
        {
            bool isW = order[i].Key;
            int local = order[i].Value;
            Group g = isW ? weapon : view;
            int src = g.Original[local];
            var n = a.Nodes[src];
            var b = new SmdBone();
            b.Name = n.Name;
            int parentSrc = n.Parent;
            int parentNew = -1;
            if (isW)
            {
                if (weapon.Map.ContainsKey(parentSrc))
                {
                    int pl = weapon.Map[parentSrc];
                    if (pl >= 0 && map.ContainsKey("w:" + pl)) parentNew = map["w:" + pl];
                }
                else
                {
                    parentNew = map["v:" + wpnPos];
                }
            }
            else
            {
                int pl = view.Map.ContainsKey(parentSrc) ? view.Map[parentSrc] : -1;
                if (pl >= 0 && map.ContainsKey("v:" + pl)) parentNew = map["v:" + pl];
            }
            b.Parent = parentNew;
            b.P = new double[] { n.T[0], n.T[1], n.T[2] };
            if (isW && src == weaponRootOriginal)
            {
                // Reparented under wpn: the reference rest pose is the identity local frame.
                b.P = new double[3];
                b.R = new double[3];
            }
            else b.R = RelaxRestEuler(n.R, n.Name);
            combined.Add(b);
        }
        return combined;
    }

    public static string ConvertFile(string glbPath, string outputDir, double fps, Action<string> log)
    {
        if (log == null) log = delegate(string s) { };
        if (String.IsNullOrWhiteSpace(glbPath) || !File.Exists(glbPath)) throw new FileNotFoundException("找不到 GLB 文件。", glbPath);
        if (fps <= 0 || Double.IsNaN(fps) || Double.IsInfinity(fps)) throw new ArgumentException("FPS 必须是大于 0 的数字。");
        if (String.IsNullOrWhiteSpace(outputDir)) throw new ArgumentException("请选择输出文件夹。");
        var a = GltfAsset.Load(glbPath);
        if (a.Skins.Count < 2) throw new InvalidDataException("GLB 需要包含 viewmodel 与武器两个 skin（当前 " + a.Skins.Count + " 个）。");
        if (a.Channels.Count == 0) throw new InvalidDataException("GLB 里没有动画通道。");
        Group g0 = BuildGroup(a, a.Skins[0], false);
        Group g1 = BuildGroup(a, a.Skins[1], true);
        Group view = g0.Original.Count >= g1.Original.Count ? g0 : g1;
        Group weapon = view == g0 ? g1 : g0;
        int weaponRootOriginal = -1;
        foreach (int src in weapon.Original) if (!weapon.Map.ContainsKey(a.Nodes[src].Parent) || weapon.Map[a.Nodes[src].Parent] == 0) { weaponRootOriginal = src; break; }
        if (weaponRootOriginal < 0) weaponRootOriginal = weapon.Original[0];
        string objectName = "weapon";
        int p = a.Nodes[weaponRootOriginal].Parent;
        if (p >= 0 && !String.IsNullOrEmpty(a.Nodes[p].Name)) objectName = a.Nodes[p].Name;
        string prefix = SafeFileStem(String.IsNullOrEmpty(a.AnimationName) ? "animation" : a.AnimationName);
        // 采样区间包含末尾时间点，避免 30 FPS 的 138 帧动作丢掉最后一帧。
        int frameCount = (int)Math.Floor(a.Duration * fps + 1e-4) + 1;
        if (frameCount < 1) frameCount = 1;
        if (frameCount > 100000) throw new InvalidDataException("动画帧数异常（" + frameCount + "）。");
        Directory.CreateDirectory(outputDir);
        string viewFile = Path.Combine(outputDir, prefix + "_viewmodel.smd");
        string weaponFile = Path.Combine(outputDir, prefix + "_" + objectName + ".smd");
        string combinedFile = Path.Combine(outputDir, Path.GetFileNameWithoutExtension(glbPath) + ".smd");

        var sb = new StringBuilder();
        WriteAnimated(sb, a, view, fps, frameCount, false, log);
        File.WriteAllText(viewFile, sb.ToString(), new UTF8Encoding(false));
        log("viewmodel 动画: " + frameCount + " 帧，" + (view.Bones.Count - 1) + " 根骨骼 -> " + viewFile);

        sb.Length = 0;
        WriteAnimated(sb, a, weapon, fps, frameCount, true, log);
        File.WriteAllText(weaponFile, sb.ToString(), new UTF8Encoding(false));
        log(objectName + " 动作: " + frameCount + " 帧，" + (weapon.Bones.Count - 1) + " 根骨骼 -> " + weaponFile);

        sb.Length = 0;
        var combined = BuildCombined(a, view, weapon, weaponRootOriginal, log);
        WriteRestAndTriangles(sb, combined);
        File.WriteAllText(combinedFile, sb.ToString(), new UTF8Encoding(false));
        log("合并模型（静止姿势）: " + (combined.Count - 1) + " 根骨骼 -> " + combinedFile);
        return viewFile + "\r\n" + weaponFile + "\r\n" + combinedFile;
    }

#if GLB_CONSOLE
    static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2) { Console.Error.WriteLine("usage: GlbToSmd.exe input.glb outputDir [fps]"); return 1; }
            double fps = args.Length > 2 ? Double.Parse(args[2], Inv) : 30.0;
            string result = ConvertFile(args[0], args[1], fps, delegate(string s) { Console.WriteLine(s); });
            Console.WriteLine("OK");
            Console.WriteLine(result);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }
#endif
}
