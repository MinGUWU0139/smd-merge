using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

/// <summary>
/// Converts textures embedded in a GLB into high-quality DXT5 full-mip-chain Source 1 VTF
/// files and creates VertexLitGeneric VMT materials for the glTF materials.
/// </summary>
public static class SmdGlbTextureConverter
{
    const int ROLE_GENERIC = 0;
    const int ROLE_COLOR = 1;
    const int ROLE_NORMAL = 2;
    const int ROLE_ORM = 3;
    const int VTF_IMAGE_FORMAT_DXT5 = 15;
    const uint VTF_FLAG_NORMAL = 0x80;
    const uint VTF_FLAG_EIGHT_BIT_ALPHA = 0x2000;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    class ImageEntry
    {
        public int Index;
        public string Name = "";
        public string MimeType = "";
        public string Uri = "";
        public int BufferView = -1;
        public int Role = ROLE_GENERIC;
        public string VtfName = "";
        public VtfResult Result;
    }

    class MaterialEntry
    {
        public int Index;
        public string Name = "";
        public string VmtName = "";
        public int BaseImage = -1;
        public int NormalImage = -1;
        public int OrmImage = -1;
        public double MetallicFactor = 1.0;
        public double RoughnessFactor = 1.0;
        public double NormalScale = 1.0;
    }

    class VtfResult
    {
        public string Name = "";
        public int Width;
        public int Height;
        public int MipCount;
        public bool HasAlpha;
        public double MeanR;
        public double MeanG;
        public double MeanB;
        public long Bytes;
    }

    static Dictionary<string, object> Dict(object value)
    {
        return value as Dictionary<string, object>;
    }

    static object[] ArrayOf(object value)
    {
        return value as object[];
    }

    static int IntValue(Dictionary<string, object> d, string key, int fallback)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
        return Convert.ToInt32(v, Inv);
    }

    static double DoubleValue(Dictionary<string, object> d, string key, double fallback)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
        return Convert.ToDouble(v, Inv);
    }

    static string StringValue(Dictionary<string, object> d, string key)
    {
        object v;
        if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
        return Convert.ToString(v, Inv);
    }

    static string SafeName(string raw, string fallback)
    {
        string s = (raw ?? "").Trim();
        if (s.Length == 0) s = fallback;
        char[] chars = s.ToCharArray();
        char[] invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            bool bad = c < 32;
            if (!bad)
            {
                for (int j = 0; j < invalid.Length; j++)
                    if (c == invalid[j]) { bad = true; break; }
            }
            if (bad) chars[i] = '_';
        }
        s = new string(chars).Trim().TrimEnd('.');
        if (s.Length > 170) s = s.Substring(0, 170);
        if (s.Length == 0) s = fallback;
        string upper = s.ToUpperInvariant();
        string[] reserved = new string[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        for (int i = 0; i < reserved.Length; i++)
            if (upper == reserved[i]) s = "_" + s;
        return s;
    }

    static string UniqueName(string wanted, HashSet<string> used)
    {
        string candidate = wanted;
        int n = 2;
        while (used.Contains(candidate))
        {
            candidate = wanted + "_" + n.ToString(Inv);
            n++;
        }
        used.Add(candidate);
        return candidate;
    }

    static int ResolveTextureImage(Dictionary<string, object> root, Dictionary<string, object> info)
    {
        if (info == null) return -1;
        int textureIndex = IntValue(info, "index", -1);
        if (textureIndex < 0) return -1;
        object[] textures = ArrayOf(root.ContainsKey("textures") ? root["textures"] : null);
        if (textures == null || textureIndex >= textures.Length)
            throw new InvalidDataException("GLB 纹理索引超出范围: " + textureIndex.ToString(Inv));
        Dictionary<string, object> texture = Dict(textures[textureIndex]);
        int source = IntValue(texture, "source", -1);
        if (source < 0)
            throw new InvalidDataException("纹理使用了不支持的扩展来源（例如 KHR_texture_basisu），没有普通图像源。");
        return source;
    }

    static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n && p < 65536) p <<= 1;
        return p;
    }

    static bool IsPowerOfTwo(int n)
    {
        return n > 0 && (n & (n - 1)) == 0;
    }

    static byte[] ReadImageBytes(Dictionary<string, object> root, byte[] glb, int binOffset, ImageEntry img, string glbPath)
    {
        if (img.BufferView >= 0)
        {
            object[] views = ArrayOf(root.ContainsKey("bufferViews") ? root["bufferViews"] : null);
            if (views == null || img.BufferView >= views.Length)
                throw new InvalidDataException("图像 bufferView 超出范围: " + img.Name);
            Dictionary<string, object> bv = Dict(views[img.BufferView]);
            int offset = IntValue(bv, "byteOffset", 0);
            int length = IntValue(bv, "byteLength", 0);
            if (offset < 0 || length <= 0 || binOffset + offset + length > glb.Length)
                throw new InvalidDataException("图像二进制范围损坏: " + img.Name);
            byte[] data = new byte[length];
            Buffer.BlockCopy(glb, binOffset + offset, data, 0, length);
            return data;
        }
        string uri = img.Uri ?? "";
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = uri.IndexOf(',');
            if (comma < 0) throw new InvalidDataException("无效的 data URI 图像: " + img.Name);
            return Convert.FromBase64String(uri.Substring(comma + 1));
        }
        if (uri.Length > 0)
        {
            string path = Uri.UnescapeDataString(uri);
            if (!Path.IsPathRooted(path)) path = Path.Combine(Path.GetDirectoryName(glbPath), path);
            if (!File.Exists(path)) throw new FileNotFoundException("GLB 引用的外部图像不存在: " + path);
            return File.ReadAllBytes(path);
        }
        throw new InvalidDataException("图像既没有 bufferView 也没有 uri: " + img.Name);
    }

    static byte[] ExtractBgra(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        byte[] data = new byte[checked(w * h * 4)];
        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), data, y * w * 4, w * 4);
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
        return data;
    }

    static byte[] DecodeToBgra(byte[] encoded, int maxDimension, out int width, out int height, out string sizeNote)
    {
        sizeNote = "";
        using (MemoryStream ms = new MemoryStream(encoded, 0, encoded.Length, false, true))
        using (Image sourceImage = Image.FromStream(ms, true, true))
        {
            int sw = sourceImage.Width;
            int sh = sourceImage.Height;
            bool pow2 = IsPowerOfTwo(sw) && IsPowerOfTwo(sh);
            if (pow2)
            {
                width = sw;
                height = sh;
                if (width > maxDimension || height > maxDimension)
                    throw new InvalidDataException("纹理尺寸超过 VTF 限制: " + width.ToString(Inv) + "x" + height.ToString(Inv));
                Bitmap sourceBitmap = sourceImage as Bitmap;
                if (sourceBitmap != null && sourceBitmap.PixelFormat == PixelFormat.Format32bppArgb)
                {
                    using (Bitmap clone = sourceBitmap.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb))
                        return ExtractBgra(clone);
                }
                using (Bitmap normalized = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(normalized))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImage(sourceImage, new Rectangle(0, 0, width, height), 0, 0, sw, sh, GraphicsUnit.Pixel);
                    }
                    return ExtractBgra(normalized);
                }
            }

            // Source 1 对 VTF 的兼容性最好的是 2 的幂尺寸；非 2 次幂输入才做一次高质量重采样。
            width = NextPowerOfTwo(sw);
            height = NextPowerOfTwo(sh);
            if (width > maxDimension || height > maxDimension)
                throw new InvalidDataException("纹理尺寸超过 VTF 限制: " + sw.ToString(Inv) + "x" + sh.ToString(Inv));
            sizeNote = "原尺寸 " + sw.ToString(Inv) + "x" + sh.ToString(Inv) + " 非 2 的幂，已高质量重采样为 " + width.ToString(Inv) + "x" + height.ToString(Inv);
            using (Bitmap scaled = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                scaled.SetResolution(sourceImage.HorizontalResolution, sourceImage.VerticalResolution);
                using (Graphics g = Graphics.FromImage(scaled))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    using (ImageAttributes attr = new ImageAttributes())
                    {
                        attr.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(sourceImage, new Rectangle(0, 0, width, height), 0, 0, sw, sh, GraphicsUnit.Pixel, attr);
                    }
                }
                return ExtractBgra(scaled);
            }
        }
    }

    static byte ClampByte(double v)
    {
        if (v <= 0.0) return 0;
        if (v >= 255.0) return 255;
        return (byte)Math.Round(v);
    }

    static List<byte[]> BuildMipChain(byte[] top, int width, int height, bool normalMap, out int mipCount)
    {
        List<byte[]> mips = new List<byte[]>();
        mips.Add(top);
        int w = width;
        int h = height;
        byte[] prev = top;
        while (w > 1 || h > 1)
        {
            int nw = Math.Max(1, w / 2);
            int nh = Math.Max(1, h / 2);
            byte[] dst = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
            {
                int sy0 = (int)((long)y * h / nh);
                int sy1 = (int)(((long)(y + 1) * h + nh - 1) / nh);
                if (sy1 <= sy0) sy1 = sy0 + 1;
                for (int x = 0; x < nw; x++)
                {
                    int sx0 = (int)((long)x * w / nw);
                    int sx1 = (int)(((long)(x + 1) * w + nw - 1) / nw);
                    if (sx1 <= sx0) sx1 = sx0 + 1;
                    int sb = 0, sg = 0, sr = 0, sa = 0, count = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                    {
                        int row = sy * w * 4;
                        for (int sx = sx0; sx < sx1; sx++)
                        {
                            int i = row + sx * 4;
                            sb += prev[i];
                            sg += prev[i + 1];
                            sr += prev[i + 2];
                            sa += prev[i + 3];
                            count++;
                        }
                    }
                    double db = sb / (double)count;
                    double dg = sg / (double)count;
                    double dr = sr / (double)count;
                    double da = sa / (double)count;
                    if (normalMap)
                    {
                        double nx = (dr / 255.0) * 2.0 - 1.0;
                        double ny = (dg / 255.0) * 2.0 - 1.0;
                        double nz = (db / 255.0) * 2.0 - 1.0;
                        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                        if (len > 1e-12)
                        {
                            nx /= len;
                            ny /= len;
                            nz /= len;
                        }
                        db = (nz * 0.5 + 0.5) * 255.0;
                        dg = (ny * 0.5 + 0.5) * 255.0;
                        dr = (nx * 0.5 + 0.5) * 255.0;
                    }
                    int o = (y * nw + x) * 4;
                    dst[o] = ClampByte(db);
                    dst[o + 1] = ClampByte(dg);
                    dst[o + 2] = ClampByte(dr);
                    dst[o + 3] = ClampByte(da);
                }
            }
            mips.Add(dst);
            prev = dst;
            w = nw;
            h = nh;
        }
        mipCount = mips.Count;
        return mips;
    }

    static void WriteVtf(string path, int width, int height, byte[] topPixels, bool normalMap, bool hasAlpha,
        double meanR, double meanG, double meanB, out int mipCount, out long totalBytes)
    {
        List<byte[]> mips = BuildMipChain(topPixels, width, height, normalMap, out mipCount);
        uint flags = 0;
        if (normalMap) flags |= VTF_FLAG_NORMAL;
        if (hasAlpha) flags |= VTF_FLAG_EIGHT_BIT_ALPHA;
        using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        using (BinaryWriter bw = new BinaryWriter(fs))
        {
            bw.Write(new byte[] { (byte)'V', (byte)'T', (byte)'F', 0 });
            bw.Write((uint)7);
            bw.Write((uint)2);
            bw.Write((uint)80);
            bw.Write((ushort)width);
            bw.Write((ushort)height);
            bw.Write(flags);
            bw.Write((ushort)1); // frames
            bw.Write((ushort)0); // first frame
            bw.Write((uint)0);
            bw.Write((float)(meanR / 255.0));
            bw.Write((float)(meanG / 255.0));
            bw.Write((float)(meanB / 255.0));
            bw.Write((uint)0);
            bw.Write((float)1.0); // bump scale
            bw.Write((int)VTF_IMAGE_FORMAT_DXT5);
            bw.Write((byte)mipCount);
            bw.Write((int)-1); // no low-res thumbnail
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1); // depth
            bw.Write(new byte[15]);
            for (int i = mips.Count - 1; i >= 0; i--)
            {
                int mw = Math.Max(1, width >> i);
                int mh = Math.Max(1, height >> i);
                bw.Write(Dxt5Encoder.Compress(mips[i], mw, mh));
            }
        }
        totalBytes = new FileInfo(path).Length;
    }

    static VtfResult ConvertImageFile(ImageEntry img, byte[] encoded, string outputDir, Action<string> say)
    {
        int w, h;
        string sizeNote;
        byte[] pixels = DecodeToBgra(encoded, 16384, out w, out h, out sizeNote);
        if (sizeNote.Length > 0) say("  " + img.Name + ": " + sizeNote);
        bool normal = img.Role == ROLE_NORMAL;
        if (normal)
        {
            // glTF tangent-space normal maps use +Y up; Source uses +Y down.
            for (int i = 0; i < pixels.Length; i += 4)
                pixels[i + 1] = (byte)(255 - pixels[i + 1]);
        }
        double sumB = 0, sumG = 0, sumR = 0;
        bool hasAlpha = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            sumB += pixels[i];
            sumG += pixels[i + 1];
            sumR += pixels[i + 2];
            if (pixels[i + 3] < 255) hasAlpha = true;
        }
        double count = (double)w * h;
        VtfResult result = new VtfResult();
        result.Name = img.VtfName;
        result.Width = w;
        result.Height = h;
        result.HasAlpha = hasAlpha;
        result.MeanB = sumB / count;
        result.MeanG = sumG / count;
        result.MeanR = sumR / count;
        string path = Path.Combine(outputDir, img.VtfName + ".vtf");
        WriteVtf(path, w, h, pixels, normal, hasAlpha, result.MeanR, result.MeanG, result.MeanB, out result.MipCount, out result.Bytes);
        string roleText = img.Role == ROLE_COLOR ? "sRGB 主色" : img.Role == ROLE_NORMAL ? "法线 (Y 已翻转为 Source 约定)" : img.Role == ROLE_ORM ? "ORM 数据 (R=AO,G=Roughness,B=Metallic)" : "原样 RGBA";
        say("  VTF: " + img.VtfName + ".vtf  " + w.ToString(Inv) + "x" + h.ToString(Inv) + "  mips=" + result.MipCount.ToString(Inv) + "  DXT5  " + roleText);
        return result;
    }

    static string FormatPhongGloss(ImageEntry img, MaterialEntry mat, byte[] encoded, string outputDir, string glossName, Action<string> say)
    {
        int w, h;
        string sizeNote;
        byte[] mra = DecodeToBgra(encoded, 16384, out w, out h, out sizeNote);
        byte[] gloss = new byte[mra.Length];
        double sumR = 0, sumG = 0;
        for (int i = 0; i < mra.Length; i += 4)
        {
            // glTF ORM: R=occlusion, G=roughness, B=metallic.
            double rough = (mra[i + 1] / 255.0) * mat.RoughnessFactor;
            double ao = mra[i + 2] / 255.0;
            if (rough < 0) rough = 0;
            if (rough > 1) rough = 1;
            if (ao < 0) ao = 0;
            if (ao > 1) ao = 1;
            double smooth = 1.0 - rough;
            // Source phong exponent map: R=0 gives a broad highlight and R=99 a tighter one.
            // Keep the working range close to the L4D2 reference gloss maps rather than chrome-sharp.
            double exponentMask = 99.0 * smooth * smooth;
            // Albedo-tint mask: $phongalbedotint reads green. Smooth surfaces tint their highlight
            // most strongly; rough or occluded areas stay softer. Keep the reference-style 85..255 range.
            double tintMask = 85.0 + 170.0 * Math.Pow(smooth, 0.35) * (0.80 + 0.20 * ao);
            byte exponentByte = ClampByte(exponentMask);
            byte tintByte = ClampByte(tintMask);
            // BGRA memory order: B is unused, G=tint mask, R=exponent mask, A=opaque.
            gloss[i] = 0;
            gloss[i + 1] = tintByte;
            gloss[i + 2] = exponentByte;
            gloss[i + 3] = 255;
            sumR += exponentByte;
            sumG += tintByte;
        }
        int mipCount;
        long bytes;
        double meanR = sumR / ((double)w * h);
        double meanG = sumG / ((double)w * h);
        string path = Path.Combine(outputDir, glossName + ".vtf");
        WriteVtf(path, w, h, gloss, false, false, meanR, meanG, 0.0, out mipCount, out bytes);
        say("  VTF: " + glossName + ".vtf  " + w.ToString(Inv) + "x" + h.ToString(Inv) + "  mips=" + mipCount.ToString(Inv) + "  DXT5  PHONG_GLOSS (R=高光指数遮罩, G=反照率染色遮罩, 由 ORM 派生)");
        return glossName;
    }

    static void AppendKey(StringBuilder sb, string key, string value)
    {
        sb.Append('\t').Append('"').Append(key).Append("\"\t\t\"").Append(value).AppendLine("\"");
    }

    static string Number(double v, string format)
    {
        return v.ToString(format, Inv);
    }

    // Accepts a plain materials path, a quoted path, or a copied $cdmaterials directive.
    // VMT texture references are relative to the game's materials root.
    static string NormalizeMaterialPath(string raw)
    {
        if (String.IsNullOrEmpty(raw)) return "";
        string s = raw.Trim();
        int directive = s.IndexOf("$cdmaterials", StringComparison.OrdinalIgnoreCase);
        if (directive >= 0) s = s.Substring(directive + "$cdmaterials".Length).TrimStart();
        if (s.StartsWith("=", StringComparison.Ordinal)) s = s.Substring(1).TrimStart();
        int quote = s.IndexOf('"');
        if (quote >= 0)
        {
            int end = s.IndexOf('"', quote + 1);
            s = end > quote ? s.Substring(quote + 1, end - quote - 1) : s.Substring(quote + 1);
        }
        s = s.Trim().Replace('\\', '/').Trim('/');
        while (s.IndexOf("//", StringComparison.Ordinal) >= 0) s = s.Replace("//", "/");
        return s.Trim('/');
    }

    static string TexturePath(string materialPath, string name)
    {
        if (String.IsNullOrEmpty(name)) return "";
        return materialPath.Length == 0 ? name : materialPath + "/" + name;
    }

    static void WriteVmt(string path, MaterialEntry mat, VtfResult baseResult, VtfResult normalResult, VtfResult ormResult, string glossName, string materialPath)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("// Generated by SMD Animation Tool. High-quality DXT5 VTFs with full mip chains.");
        sb.AppendLine("// L4D2 reference-style finish: per-texel Phong gloss, albedo tint and rim light; restrained cubemap.");
        if (materialPath.Length > 0) sb.AppendLine("// QC $cdmaterials: " + materialPath);
        sb.AppendLine("\"VertexLitGeneric\"");
        sb.AppendLine("{");
        AppendKey(sb, "$basetexture", mat.BaseImage >= 0 && baseResult != null ? TexturePath(materialPath, baseResult.Name) : "");
        if (normalResult != null)
        {
            AppendKey(sb, "$bumpmap", TexturePath(materialPath, normalResult.Name));
            AppendKey(sb, "$bumpscale", Number(mat.NormalScale, "0.######"));
        }
        AppendKey(sb, "$model", "1");
        bool hasOrm = ormResult != null;
        double metal = hasOrm ? (ormResult.MeanB / 255.0) * mat.MetallicFactor : 0.0;
        AppendKey(sb, "$surfaceprop", metal >= 0.25 ? "metal" : "plastic");
        AppendKey(sb, "$phong", "1");
        if (hasOrm && glossName.Length > 0)
        {
            // Follow the L4D2 weapon-material reference: let a per-texel gloss map drive
            // the highlight, tint it with the base texture, and keep cubemap contribution tiny.
            AppendKey(sb, "$phongexponenttexture", TexturePath(materialPath, glossName));
            AppendKey(sb, "$phongboost", "6");
            AppendKey(sb, "$phongalbedotint", "1");
        }
        else
        {
            AppendKey(sb, "$phongexponent", "32");
            AppendKey(sb, "$phongboost", "2");
        }
        AppendKey(sb, "$blendtintbybasealpha", "1");
        AppendKey(sb, "$phongfresnelranges", "[0.8 0.9 2]");
        AppendKey(sb, "$rimlight", "1");
        AppendKey(sb, "$rimlightexponent", "35");
        AppendKey(sb, "$rimmask", "1");
        AppendKey(sb, "$rimlightboost", "3");
        AppendKey(sb, "$envmap", "env_cubemap");
        AppendKey(sb, "$envmaptint", "[0.05 0.05 0.05]");
        AppendKey(sb, "$color2", "[0.88 0.88 0.88]");
        sb.AppendLine("}");
        if (hasOrm)
            sb.AppendLine("// ORM channels in the exported source texture: R=AO, G=Roughness, B=Metallic.");
        if (normalResult != null)
            sb.AppendLine("// Normal map green channel was inverted from glTF +Y-up to Source +Y-down.");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public static string ConvertFile(string glbPath, string outputDir, Action<string> log)
    {
        return ConvertFile(glbPath, outputDir, "", log);
    }

    public static string ConvertFile(string glbPath, string outputDir, string qcMaterialPath, Action<string> log)
    {
        Action<string> say = log ?? delegate(string s) { };
        if (String.IsNullOrEmpty(glbPath) || !File.Exists(glbPath))
            throw new FileNotFoundException("找不到 GLB 文件。", glbPath);
        if (String.IsNullOrEmpty(outputDir)) throw new ArgumentException("输出文件夹为空。");
        string materialPath = NormalizeMaterialPath(qcMaterialPath);
        byte[] glb = File.ReadAllBytes(glbPath);
        if (glb.Length < 20 || BitConverter.ToUInt32(glb, 0) != 0x46546C67)
            throw new InvalidDataException("不是有效的 GLB 文件。");
        if (BitConverter.ToUInt32(glb, 4) != 2) throw new InvalidDataException("只支持 GLB v2。");
        int offset = 12;
        string json = null;
        int binOffset = -1;
        while (offset + 8 <= glb.Length)
        {
            int length = BitConverter.ToInt32(glb, offset);
            uint type = BitConverter.ToUInt32(glb, offset + 4);
            int dataOffset = offset + 8;
            if (length < 0 || dataOffset + length > glb.Length) throw new InvalidDataException("GLB 数据块损坏。");
            if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(glb, dataOffset, length);
            else if (type == 0x004E4942 && binOffset < 0) binOffset = dataOffset;
            offset = dataOffset + length;
        }
        if (json == null) throw new InvalidDataException("GLB 缺少 JSON 数据块。");
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        serializer.MaxJsonLength = Int32.MaxValue;
        Dictionary<string, object> root = Dict(serializer.DeserializeObject(json));
        if (root == null) throw new InvalidDataException("GLB JSON 解析失败。");

        object[] imageObjects = ArrayOf(root.ContainsKey("images") ? root["images"] : null);
        if (imageObjects == null || imageObjects.Length == 0)
            throw new InvalidDataException("GLB 没有内嵌或引用的图像。此页签只处理带贴图的模型。");
        List<ImageEntry> images = new List<ImageEntry>();
        for (int i = 0; i < imageObjects.Length; i++)
        {
            Dictionary<string, object> d = Dict(imageObjects[i]);
            ImageEntry e = new ImageEntry();
            e.Index = i;
            e.Name = SafeName(StringValue(d, "name"), "texture_" + i.ToString(Inv));
            e.MimeType = StringValue(d, "mimeType");
            e.Uri = StringValue(d, "uri");
            e.BufferView = IntValue(d, "bufferView", -1);
            images.Add(e);
        }

        List<MaterialEntry> materials = new List<MaterialEntry>();
        object[] materialObjects = ArrayOf(root.ContainsKey("materials") ? root["materials"] : null);
        if (materialObjects != null)
        {
            for (int i = 0; i < materialObjects.Length; i++)
            {
                Dictionary<string, object> md = Dict(materialObjects[i]);
                MaterialEntry m = new MaterialEntry();
                m.Index = i;
                m.Name = SafeName(StringValue(md, "name"), "material_" + i.ToString(Inv));
                Dictionary<string, object> pbr = Dict(md.ContainsKey("pbrMetallicRoughness") ? md["pbrMetallicRoughness"] : null);
                m.MetallicFactor = DoubleValue(pbr, "metallicFactor", 1.0);
                m.RoughnessFactor = DoubleValue(pbr, "roughnessFactor", 1.0);
                m.BaseImage = ResolveTextureImage(root, Dict(pbr != null && pbr.ContainsKey("baseColorTexture") ? pbr["baseColorTexture"] : null));
                m.NormalImage = ResolveTextureImage(root, Dict(md.ContainsKey("normalTexture") ? md["normalTexture"] : null));
                Dictionary<string, object> normalInfo = Dict(md.ContainsKey("normalTexture") ? md["normalTexture"] : null);
                m.NormalScale = DoubleValue(normalInfo, "scale", 1.0);
                m.OrmImage = ResolveTextureImage(root, Dict(pbr != null && pbr.ContainsKey("metallicRoughnessTexture") ? pbr["metallicRoughnessTexture"] : null));
                if (m.BaseImage >= 0 && m.BaseImage < images.Count) images[m.BaseImage].Role = ROLE_COLOR;
                if (m.NormalImage >= 0 && m.NormalImage < images.Count) images[m.NormalImage].Role = ROLE_NORMAL;
                if (m.OrmImage >= 0 && m.OrmImage < images.Count) images[m.OrmImage].Role = ROLE_ORM;
                materials.Add(m);
            }
        }

        Directory.CreateDirectory(outputDir);
        say("开始 GLB 贴图转换：");
        say("  输入: " + glbPath);
        say("  输出: " + outputDir);
        say("  VMT 贴图路径: " + (materialPath.Length > 0 ? materialPath : "(留空，仅写贴图文件名)"));
        say("  图像 " + images.Count.ToString(Inv) + " 张，材质 " + materials.Count.ToString(Inv) + " 个；VTF 使用高质量 DXT5 (BC3) 压缩 + 完整 mipmap 链。");

        HashSet<string> usedTextureNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ImageEntry img in images) img.VtfName = UniqueName(img.Name, usedTextureNames);
        HashSet<string> usedMaterialNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenMaterialOriginal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<MaterialEntry> uniqueMaterials = new List<MaterialEntry>();
        foreach (MaterialEntry m in materials)
        {
            if (!seenMaterialOriginal.Add(m.Name))
            {
                say("  材质 \"" + m.Name + "\" 在 GLB 中重复引用，只导出一个 VMT。");
                continue;
            }
            m.VmtName = UniqueName(m.Name, usedMaterialNames);
            uniqueMaterials.Add(m);
        }

        int vtfCount = 0;
        int vmtCount = 0;
        long bytesWritten = 0;
        for (int i = 0; i < images.Count; i++)
        {
            ImageEntry img = images[i];
            byte[] encoded = ReadImageBytes(root, glb, binOffset, img, glbPath);
            img.Result = ConvertImageFile(img, encoded, outputDir, say);
            bytesWritten += img.Result.Bytes;
            vtfCount++;
        }

        foreach (MaterialEntry m in uniqueMaterials)
        {
            VtfResult baseResult = m.BaseImage >= 0 ? images[m.BaseImage].Result : null;
            VtfResult normalResult = m.NormalImage >= 0 ? images[m.NormalImage].Result : null;
            VtfResult ormResult = m.OrmImage >= 0 ? images[m.OrmImage].Result : null;
            string glossName = "";
            if (m.OrmImage >= 0)
            {
                ImageEntry ormImage = images[m.OrmImage];
                byte[] encodedOrm = ReadImageBytes(root, glb, binOffset, ormImage, glbPath);
                string wanted = m.VmtName + "_gloss";
                string actualWanted = wanted;
                int suffix = 2;
                while (usedTextureNames.Contains(actualWanted))
                {
                    actualWanted = wanted + "_" + suffix.ToString(Inv);
                    suffix++;
                }
                if (!String.Equals(actualWanted, wanted, StringComparison.OrdinalIgnoreCase))
                    say("  提示: gloss 名称冲突，改用 " + actualWanted + "。");
                usedTextureNames.Add(actualWanted);
                glossName = FormatPhongGloss(ormImage, m, encodedOrm, outputDir, actualWanted, say);
                VtfResult glossResult = new VtfResult();
                glossResult.Name = glossName;
                glossResult.Bytes = new FileInfo(Path.Combine(outputDir, glossName + ".vtf")).Length;
                bytesWritten += glossResult.Bytes;
                vtfCount++;
            }
            string vmtPath = Path.Combine(outputDir, m.VmtName + ".vmt");
            WriteVmt(vmtPath, m, baseResult, normalResult, ormResult, glossName, materialPath);
            vmtCount++;
            say("  VMT: " + m.VmtName + ".vmt  ->  " + (baseResult != null ? TexturePath(materialPath, baseResult.Name) : "(无主色)") + (normalResult != null ? " + " + TexturePath(materialPath, normalResult.Name) : "") + (glossName.Length > 0 ? " + " + TexturePath(materialPath, glossName) : ""));
        }
        say("转换完成: VTF " + vtfCount.ToString(Inv) + " 个，VMT " + vmtCount.ToString(Inv) + " 个，共 " + (bytesWritten / 1048576.0).ToString("0.00", Inv) + " MiB。");
        if (materialPath.Length > 0)
            say("VMT 内的贴图路径已写入 QC 材质路径: " + materialPath + "（相对于游戏的 materials 根目录）。");
        else
            say("将输出文件夹作为 materials 根目录使用；VMT 内的贴图名均相对该目录。");
        return outputDir;
    }
}

#if GLB_CONSOLE
class GlbToVtfConsoleProgram
{
    static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: glb2vtf_cli <input.glb> <outputDir> [qcMaterialPath]");
                return 2;
            }
            SmdGlbTextureConverter.ConvertFile(args[0], args[1], args.Length >= 3 ? args[2] : "", delegate(string s) { Console.WriteLine(s); });
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }
}
#endif
