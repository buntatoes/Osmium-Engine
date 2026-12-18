using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace Osmium.AssetGen;

public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte v in a) c = CrcTable[(c ^ v) & 0xFF] ^ (c >> 8);
        foreach (byte v in b) c = CrcTable[(c ^ v) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static void SaveRgba(string path, int width, int height, byte[] rgba)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        fs.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(fs, "IHDR", ihdr);

        byte[] raw = new byte[height * (width * 4 + 1)];
        int stride = width * 4;
        for (int y = 0; y < height; y++)
        {
            int dstOff = y * (stride + 1);
            raw[dstOff] = 1; // Sub filter for compact PNGs
            int srcOff = y * stride;
            for (int x = 0; x < stride; x++)
            {
                byte cur = rgba[srcOff + x];
                byte prev = x >= 4 ? rgba[srcOff + x - 4] : (byte)0;
                raw[dstOff + 1 + x] = (byte)(cur - prev);
            }
        }

        using var zms = new MemoryStream();
        using (var zlib = new ZLibStream(zms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }
        WriteChunk(fs, "IDAT", zms.ToArray());
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        byte[] tag = Encoding.ASCII.GetBytes(type);
        s.Write(tag);
        if (data.Length > 0) s.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(tag, data));
        s.Write(crc);
    }
}

public static class WavWriter
{
    public static void SaveMono16(string path, int sampleRate, float[] samples)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int dataBytes = samples.Length * 2;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            float v = Math.Clamp(samples[i], -1f, 1f);
            short s16 = (short)MathF.Round(v * 32767f);
            bw.Write(s16);
        }
    }
}

public sealed class MeshBuilder3D
{
    public readonly List<Vector3> Positions = new();
    public readonly List<Vector3> Normals = new();
    public readonly List<Vector2> Uvs = new();
    public readonly List<(byte j0, byte j1, byte j2, byte j3)> Joints = new();
    public readonly List<Vector4> Weights = new();
    public readonly List<ushort> Indices = new();
    public bool IsSkinned;

    private byte _curBone;

    public void SetBone(byte boneIndex)
    {
        _curBone = boneIndex;
        IsSkinned = true;
    }

    public int AddVertex(Vector3 pos, Vector3 normal, Vector2 uv, byte? boneOverride = null, byte bone2 = 0, float w2 = 0f)
    {
        int idx = Positions.Count;
        Positions.Add(pos);
        Normals.Add(normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY);
        Uvs.Add(uv);
        byte b1 = boneOverride ?? _curBone;
        Joints.Add((b1, bone2, 0, 0));
        Weights.Add(new Vector4(1f - w2, w2, 0f, 0f));
        return idx;
    }

    public void AddTri(int a, int b, int c)
    {
        Indices.Add((ushort)a);
        Indices.Add((ushort)b);
        Indices.Add((ushort)c);
    }

    public void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3? nOverride = null)
    {
        Vector3 n = nOverride ?? Vector3.Normalize(Vector3.Cross(p1 - p0, p2 - p0));
        int v0 = AddVertex(p0, n, new Vector2(0, 0));
        int v1 = AddVertex(p1, n, new Vector2(1, 0));
        int v2 = AddVertex(p2, n, new Vector2(1, 1));
        int v3 = AddVertex(p3, n, new Vector2(0, 1));
        AddTri(v0, v1, v2);
        AddTri(v0, v2, v3);
    }

    public void AddBox(Vector3 center, Vector3 size, float rotY = 0f, float rotX = 0f, float rotZ = 0f)
    {
        Vector3 h = size * 0.5f;
        Quaternion q = Quaternion.CreateFromYawPitchRoll(rotY, rotX, rotZ);
        Vector3 Xf(Vector3 v) => center + Vector3.Transform(v, q);
        Vector3 Nf(Vector3 n) => Vector3.Transform(n, q);

        // +Z
        AddQuad(Xf(new(-h.X, -h.Y, h.Z)), Xf(new(h.X, -h.Y, h.Z)), Xf(new(h.X, h.Y, h.Z)), Xf(new(-h.X, h.Y, h.Z)), Nf(Vector3.UnitZ));
        // -Z
        AddQuad(Xf(new(h.X, -h.Y, -h.Z)), Xf(new(-h.X, -h.Y, -h.Z)), Xf(new(-h.X, h.Y, -h.Z)), Xf(new(h.X, h.Y, -h.Z)), Nf(-Vector3.UnitZ));
        // +X
        AddQuad(Xf(new(h.X, -h.Y, h.Z)), Xf(new(h.X, -h.Y, -h.Z)), Xf(new(h.X, h.Y, -h.Z)), Xf(new(h.X, h.Y, h.Z)), Nf(Vector3.UnitX));
        // -X
        AddQuad(Xf(new(-h.X, -h.Y, -h.Z)), Xf(new(-h.X, -h.Y, h.Z)), Xf(new(-h.X, h.Y, h.Z)), Xf(new(-h.X, h.Y, -h.Z)), Nf(-Vector3.UnitX));
        // +Y
        AddQuad(Xf(new(-h.X, h.Y, h.Z)), Xf(new(h.X, h.Y, h.Z)), Xf(new(h.X, h.Y, -h.Z)), Xf(new(-h.X, h.Y, -h.Z)), Nf(Vector3.UnitY));
        // -Y
        AddQuad(Xf(new(-h.X, -h.Y, -h.Z)), Xf(new(h.X, -h.Y, -h.Z)), Xf(new(h.X, -h.Y, h.Z)), Xf(new(-h.X, -h.Y, h.Z)), Nf(-Vector3.UnitY));
    }

    public void AddCylinder(Vector3 bottomCenter, float radiusBottom, float radiusTop, float height, int segs = 12, bool capTop = true, bool capBottom = true)
    {
        for (int i = 0; i < segs; i++)
        {
            float a0 = i * MathF.Tau / segs;
            float a1 = (i + 1) * MathF.Tau / segs;
            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0);
            float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
            var p0 = bottomCenter + new Vector3(c0 * radiusBottom, 0, s0 * radiusBottom);
            var p1 = bottomCenter + new Vector3(c1 * radiusBottom, 0, s1 * radiusBottom);
            var p2 = bottomCenter + new Vector3(c1 * radiusTop, height, s1 * radiusTop);
            var p3 = bottomCenter + new Vector3(c0 * radiusTop, height, s0 * radiusTop);
            var n = Vector3.Normalize(new Vector3((c0 + c1) * 0.5f, (radiusBottom - radiusTop) / MathF.Max(height, 0.01f), (s0 + s1) * 0.5f));
            AddQuad(p1, p0, p3, p2, n);
            if (capTop && radiusTop > 1e-4f)
            {
                int vc = AddVertex(bottomCenter + new Vector3(0, height, 0), Vector3.UnitY, new(0.5f, 0.5f));
                int va = AddVertex(p2, Vector3.UnitY, new(0.5f + c1 * 0.5f, 0.5f + s1 * 0.5f));
                int vb = AddVertex(p3, Vector3.UnitY, new(0.5f + c0 * 0.5f, 0.5f + s0 * 0.5f));
                AddTri(vc, va, vb);
            }
            if (capBottom && radiusBottom > 1e-4f)
            {
                int vc = AddVertex(bottomCenter, -Vector3.UnitY, new(0.5f, 0.5f));
                int va = AddVertex(p0, -Vector3.UnitY, new(0.5f + c0 * 0.5f, 0.5f + s0 * 0.5f));
                int vb = AddVertex(p1, -Vector3.UnitY, new(0.5f + c1 * 0.5f, 0.5f + s1 * 0.5f));
                AddTri(vc, va, vb);
            }
        }
    }

    public void AddCone(Vector3 bottomCenter, float radius, float height, int segs = 10)
    {
        var apex = bottomCenter + new Vector3(0, height, 0);
        for (int i = 0; i < segs; i++)
        {
            float a0 = i * MathF.Tau / segs;
            float a1 = (i + 1) * MathF.Tau / segs;
            float am = (a0 + a1) * 0.5f;
            var p0 = bottomCenter + new Vector3(MathF.Cos(a0) * radius, 0, MathF.Sin(a0) * radius);
            var p1 = bottomCenter + new Vector3(MathF.Cos(a1) * radius, 0, MathF.Sin(a1) * radius);
            var n = Vector3.Normalize(new Vector3(MathF.Cos(am), radius / MathF.Max(height, 0.01f), MathF.Sin(am)));
            int vApex = AddVertex(apex, n, new(0.5f, 1f));
            int v1 = AddVertex(p1, n, new(1f, 0f));
            int v0 = AddVertex(p0, n, new(0f, 0f));
            AddTri(vApex, v1, v0);
            int vc = AddVertex(bottomCenter, -Vector3.UnitY, new(0.5f, 0.5f));
            int vb0 = AddVertex(p0, -Vector3.UnitY, new(0, 0));
            int vb1 = AddVertex(p1, -Vector3.UnitY, new(1, 0));
            AddTri(vc, vb0, vb1);
        }
    }

    public void AddSphere(Vector3 center, Vector3 radii, int stacks = 8, int slices = 12, int noiseSeed = 0, float noiseAmp = 0f)
    {
        int baseIdx = Positions.Count;
        for (int y = 0; y <= stacks; y++)
        {
            float v = (float)y / stacks;
            float phi = (0.5f - v) * MathF.PI;
            float cp = MathF.Cos(phi), sp = MathF.Sin(phi);
            for (int x = 0; x <= slices; x++)
            {
                float u = (float)x / slices;
                float th = u * MathF.Tau;
                var dir = new Vector3(MathF.Cos(th) * cp, sp, MathF.Sin(th) * cp);
                float jitter = 1f;
                if (noiseAmp > 0f)
                {
                    float h = MathF.Sin(dir.X * 5.3f + noiseSeed) * MathF.Cos(dir.Y * 4.7f + noiseSeed * 1.7f) * MathF.Sin(dir.Z * 6.1f - noiseSeed);
                    jitter = 1f + h * noiseAmp;
                }
                var p = center + new Vector3(dir.X * radii.X, dir.Y * radii.Y, dir.Z * radii.Z) * jitter;
                AddVertex(p, dir, new Vector2(u, v));
            }
        }
        int rw = slices + 1;
        for (int y = 0; y < stacks; y++)
        {
            for (int x = 0; x < slices; x++)
            {
                int i0 = baseIdx + y * rw + x;
                int i1 = i0 + 1;
                int i2 = i0 + rw;
                int i3 = i2 + 1;
                AddTri(i0, i1, i2);
                AddTri(i1, i3, i2);
            }
        }
    }
}

public readonly record struct RigBoneDef(string Name, int Parent, Vector3 Translation);
public readonly record struct RigAnimClipDef(string Name, float Duration, int TargetBone, Quaternion RotStart, Quaternion RotMid, Quaternion RotEnd);

public static class GlbWriter
{
    public static void SaveGlb(
        string path,
        MeshBuilder3D mesh,
        Vector4 baseColor,
        float metallic,
        float roughness,
        RigBoneDef[]? rigBones = null,
        RigAnimClipDef[]? rigAnims = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bin = new MemoryStream();
        using var bw = new BinaryWriter(bin);

        int Pad4()
        {
            while ((bin.Length & 3) != 0) bw.Write((byte)0);
            return (int)bin.Length;
        }

        Vector3 minP = new(float.MaxValue), maxP = new(float.MinValue);
        int offPos = Pad4();
        foreach (var p in mesh.Positions)
        {
            minP = Vector3.Min(minP, p);
            maxP = Vector3.Max(maxP, p);
            bw.Write(p.X); bw.Write(p.Y); bw.Write(p.Z);
        }
        int lenPos = (int)bin.Length - offPos;

        int offNrm = Pad4();
        foreach (var n in mesh.Normals) { bw.Write(n.X); bw.Write(n.Y); bw.Write(n.Z); }
        int lenNrm = (int)bin.Length - offNrm;

        int offUv = Pad4();
        foreach (var uv in mesh.Uvs) { bw.Write(uv.X); bw.Write(uv.Y); }
        int lenUv = (int)bin.Length - offUv;

        int offIdx = Pad4();
        foreach (ushort ix in mesh.Indices) bw.Write(ix);
        int lenIdx = (int)bin.Length - offIdx;

        var views = new List<string>
        {
            $"{{\"buffer\":0,\"byteOffset\":{offPos},\"byteLength\":{lenPos}}}",
            $"{{\"buffer\":0,\"byteOffset\":{offNrm},\"byteLength\":{lenNrm}}}",
            $"{{\"buffer\":0,\"byteOffset\":{offUv},\"byteLength\":{lenUv}}}",
            $"{{\"buffer\":0,\"byteOffset\":{offIdx},\"byteLength\":{lenIdx}}}"
        };
        var accs = new List<string>
        {
            $"{{\"bufferView\":0,\"componentType\":5126,\"count\":{mesh.Positions.Count},\"type\":\"VEC3\",\"min\":[{F(minP.X)},{F(minP.Y)},{F(minP.Z)}],\"max\":[{F(maxP.X)},{F(maxP.Y)},{F(maxP.Z)}]}}",
            $"{{\"bufferView\":1,\"componentType\":5126,\"count\":{mesh.Normals.Count},\"type\":\"VEC3\"}}",
            $"{{\"bufferView\":2,\"componentType\":5126,\"count\":{mesh.Uvs.Count},\"type\":\"VEC2\"}}",
            $"{{\"bufferView\":3,\"componentType\":5123,\"count\":{mesh.Indices.Count},\"type\":\"SCALAR\"}}"
        };

        string skinAttrs = "";
        string nodesJson = "";
        string skinsJson = "";
        string animsJson = "";

        if (rigBones != null && rigBones.Length > 0)
        {
            int offJ = Pad4();
            foreach (var j in mesh.Joints) { bw.Write(j.j0); bw.Write(j.j1); bw.Write(j.j2); bw.Write(j.j3); }
            int lenJ = (int)bin.Length - offJ;

            int offW = Pad4();
            foreach (var w in mesh.Weights) { bw.Write(w.X); bw.Write(w.Y); bw.Write(w.Z); bw.Write(w.W); }
            int lenW = (int)bin.Length - offW;

            int jView = views.Count; views.Add($"{{\"buffer\":0,\"byteOffset\":{offJ},\"byteLength\":{lenJ}}}");
            int wView = views.Count; views.Add($"{{\"buffer\":0,\"byteOffset\":{offW},\"byteLength\":{lenW}}}");
            int jAcc = accs.Count; accs.Add($"{{\"bufferView\":{jView},\"componentType\":5121,\"count\":{mesh.Joints.Count},\"type\":\"VEC4\"}}");
            int wAcc = accs.Count; accs.Add($"{{\"bufferView\":{wView},\"componentType\":5126,\"count\":{mesh.Weights.Count},\"type\":\"VEC4\"}}");
            skinAttrs = $",\"JOINTS_0\":{jAcc},\"WEIGHTS_0\":{wAcc}";

            // Compute bind world translations to build exact inverse bind matrices
            var worldT = new Vector3[rigBones.Length];
            for (int i = 0; i < rigBones.Length; i++)
            {
                worldT[i] = rigBones[i].Parent >= 0
                    ? worldT[rigBones[i].Parent] + rigBones[i].Translation
                    : rigBones[i].Translation;
            }
            int offIbm = Pad4();
            for (int i = 0; i < rigBones.Length; i++)
            {
                // Column-major translation matrix for -worldT[i]
                float[] m = {
                    1,0,0,0,
                    0,1,0,0,
                    0,0,1,0,
                    -worldT[i].X, -worldT[i].Y, -worldT[i].Z, 1
                };
                foreach (float v in m) bw.Write(v);
            }
            int lenIbm = (int)bin.Length - offIbm;
            int ibmView = views.Count; views.Add($"{{\"buffer\":0,\"byteOffset\":{offIbm},\"byteLength\":{lenIbm}}}");
            int ibmAcc = accs.Count; accs.Add($"{{\"bufferView\":{ibmView},\"componentType\":5126,\"count\":{rigBones.Length},\"type\":\"MAT4\"}}");

            var childrenByNode = new List<int>[rigBones.Length];
            for (int i = 0; i < rigBones.Length; i++) childrenByNode[i] = new List<int>();
            for (int i = 0; i < rigBones.Length; i++)
                if (rigBones[i].Parent >= 0) childrenByNode[rigBones[i].Parent].Add(i);

            var nodeEntries = new List<string>();
            for (int i = 0; i < rigBones.Length; i++)
            {
                var b = rigBones[i];
                string ch = childrenByNode[i].Count > 0 ? $",\"children\":[{string.Join(',', childrenByNode[i])}]" : "";
                nodeEntries.Add($"{{\"name\":\"{b.Name}\",\"translation\":[{F(b.Translation.X)},{F(b.Translation.Y)},{F(b.Translation.Z)}]{ch}}}");
            }
            // Mesh node references skin 0
            nodeEntries.Add($"{{\"name\":\"SkinnedMesh\",\"mesh\":0,\"skin\":0}}");
            nodesJson = $",\"nodes\":[{string.Join(',', nodeEntries)}]";
            var jointIndices = string.Join(',', Enumerable.Range(0, rigBones.Length));
            skinsJson = $",\"skins\":[{{\"joints\":[{jointIndices}],\"inverseBindMatrices\":{ibmAcc}}}]";

            if (rigAnims != null && rigAnims.Length > 0)
            {
                var animEntries = new List<string>();
                foreach (var cl in rigAnims)
                {
                    int offT = Pad4();
                    bw.Write(0f); bw.Write(cl.Duration * 0.5f); bw.Write(cl.Duration);
                    int lenT = (int)bin.Length - offT;

                    int offR = Pad4();
                    void WriteQ(Quaternion q) { q = Quaternion.Normalize(q); bw.Write(q.X); bw.Write(q.Y); bw.Write(q.Z); bw.Write(q.W); }
                    WriteQ(cl.RotStart); WriteQ(cl.RotMid); WriteQ(cl.RotEnd);
                    int lenR = (int)bin.Length - offR;

                    int tv = views.Count; views.Add($"{{\"buffer\":0,\"byteOffset\":{offT},\"byteLength\":{lenT}}}");
                    int rv = views.Count; views.Add($"{{\"buffer\":0,\"byteOffset\":{offR},\"byteLength\":{lenR}}}");
                    int ta = accs.Count; accs.Add($"{{\"bufferView\":{tv},\"componentType\":5126,\"count\":3,\"type\":\"SCALAR\",\"min\":[0],\"max\":[{F(cl.Duration)}]}}");
                    int ra = accs.Count; accs.Add($"{{\"bufferView\":{rv},\"componentType\":5126,\"count\":3,\"type\":\"VEC4\"}}");
                    animEntries.Add(
                        $"{{\"name\":\"{cl.Name}\",\"samplers\":[{{\"input\":{ta},\"output\":{ra}}}]," +
                        $"\"channels\":[{{\"sampler\":0,\"target\":{{\"node\":{cl.TargetBone},\"path\":\"rotation\"}}}}]}}");
                }
                animsJson = $",\"animations\":[{string.Join(',', animEntries)}]";
            }
        }

        Pad4();
        byte[] binData = bin.ToArray();

        string json =
            $"{{\"asset\":{{\"version\":\"2.0\",\"generator\":\"Osmium Engine AssetGen\"}}," +
            $"\"buffers\":[{{\"byteLength\":{binData.Length}}}]," +
            $"\"bufferViews\":[{string.Join(',', views)}]," +
            $"\"accessors\":[{string.Join(',', accs)}]," +
            $"\"materials\":[{{\"pbrMetallicRoughness\":{{\"baseColorFactor\":[{F(baseColor.X)},{F(baseColor.Y)},{F(baseColor.Z)},{F(baseColor.W)}],\"metallicFactor\":{F(metallic)},\"roughnessFactor\":{F(roughness)}}}}}]," +
            $"\"meshes\":[{{\"primitives\":[{{\"attributes\":{{\"POSITION\":0,\"NORMAL\":1,\"TEXCOORD_0\":2{skinAttrs}}},\"indices\":3,\"material\":0}}]}}]" +
            $"{nodesJson}{skinsJson}{animsJson}}}";

        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        int jsonPad = (4 - (jsonBytes.Length & 3)) & 3;
        byte[] jsonPadded = new byte[jsonBytes.Length + jsonPad];
        Array.Copy(jsonBytes, jsonPadded, jsonBytes.Length);
        for (int i = 0; i < jsonPad; i++) jsonPadded[jsonBytes.Length + i] = (byte)' ';

        uint totalLen = (uint)(12 + 8 + jsonPadded.Length + 8 + binData.Length);
        using var fs = File.Create(path);
        using var outBw = new BinaryWriter(fs);
        outBw.Write(0x46546C67u); // "glTF"
        outBw.Write(2u);
        outBw.Write(totalLen);
        outBw.Write((uint)jsonPadded.Length);
        outBw.Write(0x4E4F534Au); // "JSON"
        outBw.Write(jsonPadded);
        outBw.Write((uint)binData.Length);
        outBw.Write(0x004E4942u); // "BIN\0"
        outBw.Write(binData);
    }

    private static string F(float v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}
