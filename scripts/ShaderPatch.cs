using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

// Unity 2017 serialized file v17. Only our compiled shaders are embedded.
// The player supplies the original file, all unchanged passes and their metadata.
static class ShaderPatch
{
    const int DataStart = 14224;
    static readonly string[] Names = { "_DinnRay", "_DinnAcross", "_DinnUp", "_DinnEye", "_LastCameraDepthTexture" };
    static readonly int[] Registers = { 0, 16, 48, 64 };

    static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Unexpected shader layout for Obra Dinn 1.2.122.");
    }

    static int Read(byte[] src, int at) => BitConverter.ToInt32(src, at);
    static void Put(byte[] dst, int at, int value) => BitConverter.GetBytes(value).CopyTo(dst, at);

    static byte[] Slice(byte[] src, int first, int end)
    {
        byte[] result = new byte[end-first];
        Buffer.BlockCopy(src, first, result, 0, result.Length);
        return result;
    }

    static byte[] Join(params byte[][] pieces)
    {
        using (var buffer = new MemoryStream())
        {
            foreach (byte[] part in pieces) buffer.Write(part, 0, part.Length);
            return buffer.ToArray();
        }
    }

    static byte[] Words(params int[] values)
    {
        byte[] result = new byte[values.Length*4];
        Buffer.BlockCopy(values, 0, result, 0, result.Length);
        return result;
    }

    static byte[] Name(string value) =>
        Join(Words(value.Length), Encoding.ASCII.GetBytes(value), new byte[(-value.Length)&3]);

    static byte[] Code(string name)
    {
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".cso"))
        using (var output = new MemoryStream())
        {
            input.CopyTo(output);
            byte[] bytes = output.ToArray();
            Check(Read(bytes, 0) == 0x43425844 && Read(bytes, 24) == bytes.Length);
            return bytes;
        }
    }

    // One raw LZ4 block per D3D11 program table. New blocks use a literal run.
    static byte[] Unpack(byte[] src, int at, int count, int size)
    {
        Check(Read(src,at)==count && Read(src,at+4)==1 && Read(src,at+8)==size && Read(src,at+12)==count);
        return UnpackRaw(src, at + 16, count, size);
    }

    static byte[] PackRaw(byte[] data)
    {
        using (var blob = new MemoryStream())
        {
            blob.WriteByte(0xf0);
            int n = data.Length-15;
            for (;n>=255;n-=255) blob.WriteByte(255);
            blob.WriteByte((byte)n);
            blob.Write(data,0,data.Length);
            return blob.ToArray();
        }
    }

    static byte[] Pack(byte[] data)
    {
        byte[] blob = PackRaw(data);
        int count = blob.Length;
        return Join(Words(count,1,data.Length,count),blob,new byte[(-count)&3]);
    }

    static byte[] Append(byte[] src, int entry, byte[] obj)
    {
        int start = (src.Length+15)&~15;
        byte[] result = Join(src,new byte[start-src.Length],obj);
        Put(result,entry+8,start-DataStart);
        Put(result,entry+12,obj.Length);
        var length = BitConverter.GetBytes(result.Length);
        Array.Reverse(length);
        length.CopyTo(result,4);
        return result;
    }

    static byte[] Ocean(byte[] src)
    {
        const int start = DataStart+1019392, at = start+3016;
        Check(Read(src,780)==32 && Read(src,788)==1019392 && Read(src,792)==4492);
        byte[] data = Unpack(src,at,1427,3148);
        Check(Read(data,0)==2 && Read(data,4)==1544 && Read(data,1572)==1162);
        byte[] vs = Code("Ocean");
        Put(data,8,1604+vs.Length-1156);
        Put(data,1572,6+vs.Length);
        var updated = Join(Slice(data,0,1582),vs,Slice(data,1582+1156,data.Length));
        return Append(src,780,Join(Slice(src,start,at),Pack(updated),Slice(src,at+16+1428,start+4492)));
    }

    static byte[] Resolve(byte[] data, bool diffusion)
    {
        int start = diffusion ? 74 : 38;
        int n = diffusion ? 4 : 3;
        byte[] ps = Code(diffusion ? "Diffuse" : "Dots");
        int header = start+Read(data,start-10)-6+2;
        Check(Read(data,start)==0x43425844 && Read(data,header+28)==n-1);
        byte[] meta = Join(Words(0,0,2,0,0,0,0),Name("$Globals"),Words(224,4));
        for (int i=0;i<4;i++) meta=Join(meta,Name(Names[i]),Words(0,1,4,0,0,Registers[i]));
        return Join(Slice(data,0,start-10),Words(ps.Length+6),new byte[]{1,(byte)n,1,(byte)n,0,0},
            ps,new byte[2],meta,Words(0,n+1),Slice(data,header+32,data.Length),
            Name(Names[4]),Words(0,n-1,2+((n-1)<<8),0),Name("$Globals"),Words(1,0,0));
    }

    static byte[] Descriptor(byte[] src, int at, bool diffusion)
    {
        int n = diffusion ? 3 : 2;
        int size = diffusion ? 32 : 28;
        Check(Read(src,at)==(diffusion?11:9) && Read(src,at+size)==n);
        var desc = Join(Slice(src,at,at+size),Words(n+1),Slice(src,at+size+4,at+size+4+n*16),
                        Words(22,n,n,512,0,1,0,0,4));
        for (int i=0;i<4;i++) desc=Join(desc,Words(18+i,Registers[i],0,1024));
        return Join(desc,Words(0,224,1,0,0,0,0,33));
    }

    static byte[] Dither(byte[] src)
    {
        const int start = DataStart+1042376, at = 1068736;
        Check(Read(src,880)==37 && Read(src,888)==1042376 && Read(src,892)==19416);
        byte[] data = Unpack(src,at,7230,40924);
        Check(Read(data,0)==16 && Read(src,1060080)==18);
        byte[] table = Slice(data,0,132);
        for (int i=0;i<16;i++)
        {
            int pos = Read(data,4+i*8);
            byte[] entry = Slice(data,pos,pos+Read(data,8+i*8));
            if (i==9 || i==11) entry = Resolve(entry,i==11);
            Put(table,4+i*8,table.Length);
            Put(table,8+i*8,entry.Length);
            table = Join(table,entry);
        }
        byte[] names = new byte[0];
        for (int i=0;i<Names.Length;i++) names = Join(names,Name(Names[i]),Words(18+i));
        return Append(src,880,Join(Slice(src,start,1060080),Words(18+Names.Length),
            Slice(src,1060084,1060552),names,Slice(src,1060552,1063104),Descriptor(src,1063104,false),
            Slice(src,1063192,1063344),Descriptor(src,1063344,true),Slice(src,1063452,at),Pack(table),
            Slice(src,at+16+7232,start+19416)));
    }

    static byte[] UnpackRaw(byte[] src, int p, int count, int size)
    {
        int end = p + count, j = 0;
        byte[] data = new byte[size];
        Func<int, int> length = (int n) =>
        {
            if (n == 15)
            {
                int extra;
                do { extra = src[p++]; n += extra; } while (extra == 255);
            }
            return n;
        };
        while (p < end)
        {
            int flags = src[p++];
            int n = length(flags >> 4);
            Buffer.BlockCopy(src, p, data, j, n);
            p += n;
            j += n;
            if (p == end) break;
            int distance = src[p] + (src[p + 1] << 8);
            p += 2;
            Check(distance > 0 && distance <= j);
            for (int i = length(flags & 15) + 4; i > 0; --i, ++j) data[j] = data[j - distance];
        }
        Check(j == size && p == end);
        return data;
    }

    static int FindBytes(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        throw new InvalidDataException("Unexpected Metal shader source layout.");
    }

    static byte[] MacDitherMsl(bool diffusion)
    {
        string diffParam = diffusion
            ? "    sampler sampler_DiffusionResultTex [[ sampler (2) ]],\n"
              + "    sampler sampler_LastCameraDepthTexture [[ sampler (3) ]],\n"
              + "    texture2d<float, access::sample > _MainTex [[ texture (0) ]] ,\n"
              + "    texture2d<float, access::sample > _DitherTex [[ texture (1) ]] ,\n"
              + "    texture2d<float, access::sample > _DiffusionResultTex [[ texture (2) ]] ,\n"
              + "    texture2d<float, access::sample > _LastCameraDepthTexture [[ texture (3) ]] ,\n"
            : "    sampler sampler_LastCameraDepthTexture [[ sampler (2) ]],\n"
              + "    texture2d<float, access::sample > _MainTex [[ texture (0) ]] ,\n"
              + "    texture2d<float, access::sample > _DitherTex [[ texture (1) ]] ,\n"
              + "    texture2d<float, access::sample > _LastCameraDepthTexture [[ texture (2) ]] ,\n";
        string diffBody = diffusion
            ? "    float diffused = _DiffusionResultTex.sample(sampler_DiffusionResultTex, uv).z;\n"
              + "    if ((flags & 32u) != 0u) ink = diffused;\n"
            : "";
        string source =
            "#include <metal_stdlib>\n"
            + "#include <metal_texture>\n"
            + "using namespace metal;\n\n"
            + "#ifndef XLT_REMAP_O\n"
            + "\t#define XLT_REMAP_O {0, 1, 2, 3, 4, 5, 6, 7}\n"
            + "#endif\n"
            + "constexpr constant uint xlt_remap_o[] = XLT_REMAP_O;\n\n"
            + "struct FGlobals_Type\n{\n"
            + "    float4 _DinnRay;\n"
            + "    float4 _DinnAcross;\n"
            + "    float4 _DinnUp;\n"
            + "    float4 _DinnEye;\n"
            + "};\n\n"
            + "struct Mtl_FragmentIn\n{\n"
            + "    float2 TEXCOORD0 [[ user(TEXCOORD0) ]] ;\n"
            + "    float2 TEXCOORD5 [[ user(TEXCOORD5) ]] ;\n"
            + "};\n\n"
            + "struct Mtl_FragmentOut\n{\n"
            + "    float4 SV_Target0 [[ color(xlt_remap_o[0]) ]];\n"
            + "};\n\n"
            + "static inline float2 planeUV(float3 p, float3 axis)\n{\n"
            + "    if (axis.y >= max(axis.x, axis.z)) return p.xz;\n"
            + "    return axis.x > axis.z ? p.zy : p.xy;\n"
            + "}\n\n"
            + "static inline float2 skyUV(float3 ray, float skyScale)\n{\n"
            + "    float3 a = abs(ray);\n"
            + "    float2 s = planeUV(ray, a) / max(a.x, max(a.y, a.z));\n"
            + "    return s * (0.78539816f + 0.273f * (1.0f - abs(s))) * skyScale;\n"
            + "}\n\n"
            + "fragment Mtl_FragmentOut xlatMtlMain(\n"
            + "    constant FGlobals_Type& FGlobals [[ buffer(0) ]],\n"
            + "    sampler sampler_MainTex [[ sampler (0) ]],\n"
            + "    sampler sampler_DitherTex [[ sampler (1) ]],\n"
            + diffParam
            + "    Mtl_FragmentIn input [[ stage_in ]])\n{\n"
            + "    Mtl_FragmentOut output;\n"
            + "    float2 uv = input.TEXCOORD0.xy;\n"
            + "    float4 scene = _MainTex.sample(sampler_MainTex, uv);\n"
            + "    uint flags = (uint)rint(scene.w * 255.0f);\n"
            + "    float2 tile = input.TEXCOORD5.xy;\n"
            + "    if (FGlobals._DinnRay.w > 0.0f)\n    {\n"
            + "        float3 ray = FGlobals._DinnRay.xyz + uv.x * FGlobals._DinnAcross.xyz + uv.y * FGlobals._DinnUp.xyz;\n"
            + "        float raw = _LastCameraDepthTexture.sample(sampler_LastCameraDepthTexture, uv, level(0)).x;\n"
            + "        float3 delta = ray / (FGlobals._DinnUp.w + raw * FGlobals._DinnAcross.w);\n"
            + "        float3 axis = abs(cross(dfdx(delta), dfdy(delta)));\n"
            + "        if (raw <= 0.0f)\n            tile = skyUV(ray, FGlobals._DinnRay.w);\n"
            + "        else\n            tile = planeUV(FGlobals._DinnEye.xyz + delta, axis) * FGlobals._DinnEye.w;\n"
            + "    }\n"
            + "    float2 pattern = _DitherTex.sample(sampler_DitherTex, tile, level(0)).xy;\n"
            + "    float ink = step(((flags & 16u) != 0u) ? pattern.x : pattern.y, scene.x);\n"
            + diffBody
            + "    float outline = scene.y * step(pattern.y, scene.z);\n"
            + "    ink = mix(ink, (float)(flags & 1u), outline);\n"
            + "    float invert = (float)((flags >> 1u) & 1u);\n"
            + "    float solid = (float)((flags >> 3u) & 1u);\n"
            + "    output.SV_Target0 = float4(mix(ink, 1.0f - step(0.5f, ink), invert), invert, outline, solid);\n"
            + "    return output;\n}\n";
        return Encoding.UTF8.GetBytes(source);
    }

    static byte[] MacOcean(byte[] src)
    {
        const int entry = 780, platOff = 2972;
        int relStart = Read(src, entry + 8), objSize = Read(src, entry + 12);
        Check(Read(src, entry) == 32 && objSize == 6192);
        byte[] blob = Slice(src, DataStart + relStart, DataStart + relStart + objSize);
        Check(Read(blob, platOff) == 2 && Read(blob, platOff + 4) == 14 && Read(blob, platOff + 8) == 15);
        int off0 = Read(blob, platOff + 16), off1 = Read(blob, platOff + 20);
        int clen0 = Read(blob, platOff + 28), clen1 = Read(blob, platOff + 32);
        int dlen0 = Read(blob, platOff + 40), dlen1 = Read(blob, platOff + 44);
        int blen = Read(blob, platOff + 48), blobStart = platOff + 52;
        Check(blen == clen0 + clen1);
        byte[] metalRaw = UnpackRaw(blob, blobStart + off0, clen0, dlen0);
        Check(Read(metalRaw, 0) == 2);
        int p0 = Read(metalRaw, 4), l0 = Read(metalRaw, 8), p1 = Read(metalRaw, 12), l1 = Read(metalRaw, 16);
        byte[] sub0 = Slice(metalRaw, p0, p0 + l0), sub1 = Slice(metalRaw, p1, p1 + l1);
        int mi = FindBytes(sub0, Encoding.ASCII.GetBytes("#include <metal_stdlib>"));
        byte[] needle = Encoding.ASCII.GetBytes("    return output;\n}\n");
        int retPos = FindBytes(sub0, needle);
        int mslEnd = retPos + needle.Length, mslPadEnd = (mslEnd + 3) & ~3;
        byte[] inject = Encoding.ASCII.GetBytes(
            "    if (input.TEXCOORD0.w < -0.5) {\n"
            + "        output.TEXCOORD1.xw = float2(0.5 * input.TEXCOORD0.z, -input.TEXCOORD0.w);\n"
            + "    }\n    return output;\n}\n");
        byte[] newMsl = Join(Slice(sub0, mi, retPos), inject);
        byte[] hdr = Slice(sub0, 0, mi);
        Put(hdr, mi - 20, 16 + newMsl.Length);
        byte[] newSub0 = Join(hdr, newMsl, new byte[(-newMsl.Length) & 3], Slice(sub0, mslPadEnd, sub0.Length));
        byte[] newMetalRaw = Join(Words(2, 20, newSub0.Length, 20 + newSub0.Length, sub1.Length), newSub0, sub1);
        byte[] newMetalComp = PackRaw(newMetalRaw);
        byte[] glComp = Slice(blob, blobStart + off1, blobStart + off1 + clen1);
        int newBlen = newMetalComp.Length + glComp.Length;
        byte[] newTable = Words(2, 14, 15, 2, 0, newMetalComp.Length, 2, newMetalComp.Length, glComp.Length,
            2, newMetalRaw.Length, dlen1, newBlen);
        int oldEnd = blobStart + ((blen + 3) & ~3);
        return Append(src, entry, Join(Slice(blob, 0, platOff), newTable, newMetalComp, glComp,
            new byte[(-newBlen) & 3], Slice(blob, oldEnd, blob.Length)));
    }

    static byte[] MacDitherSubprogram(byte[] sub, bool diffusion)
    {
        int[] macRegs = { 0, 16, 32, 48 };
        int mi = FindBytes(sub, Encoding.ASCII.GetBytes("#include <metal_stdlib>"));
        byte[] endMarker = Encoding.ASCII.GetBytes("return output;\n}\n");
        int mslEnd = FindBytes(sub, endMarker) + endMarker.Length;
        byte[] tail = Slice(sub, (mslEnd + 3) & ~3, sub.Length);
        int nOrigTex = diffusion ? 3 : 2;
        Check(Read(tail, 8) == 1 && Read(tail, 28) == nOrigTex);
        byte[] newMsl = MacDitherMsl(diffusion);
        byte[] hdr = Slice(sub, 0, mi);
        Put(hdr, mi - 20, 16 + newMsl.Length);
        byte[] cbuf = Join(Name("FGlobals"), Words(64, 4));
        for (int i = 0; i < 4; i++) cbuf = Join(cbuf, Name(Names[i]), Words(0, 1, 4, 0, 0, macRegs[i]));
        byte[] depthBind = Join(Name(Names[4]), Words(0, nOrigTex, 2 + (nOrigTex << 8), 0));
        byte[] cbufBind = Join(Name("FGlobals"), Words(1, 0, 0));
        byte[] newTail = Join(Words(0, 0, 2, 0, 0, 0, 0), cbuf, Words(0, nOrigTex + 2),
            Slice(tail, 32, tail.Length), depthBind, cbufBind);
        return Join(hdr, newMsl, new byte[(-newMsl.Length) & 3], newTail);
    }

    static byte[] MacDescriptor(byte[] blob, int at, bool diffusion, out int endPos)
    {
        int[] macRegs = { 0, 16, 32, 48 };
        int nTex = diffusion ? 3 : 2, prefix = diffusion ? 32 : 28;
        Check(Read(blob, at) == (diffusion ? 11 : 9) && Read(blob, at + prefix) == nTex);
        int texEnd = at + prefix + 4 + nTex * 16;
        Check(Read(blob, texEnd + 20) == 33);
        endPos = texEnd + 24;
        byte[] desc = Join(Slice(blob, at, at + prefix), Words(nTex + 1), Slice(blob, at + prefix + 4, texEnd),
            Words(20, nTex, nTex, 512, 0, 1, 12, 0, 4));
        for (int i = 0; i < 4; i++) desc = Join(desc, Words(16 + i, macRegs[i], 0, 1024));
        return Join(desc, Words(0, 64, 1, 12, 0, 0, 0, 33));
    }

    static byte[] MacDither(byte[] src)
    {
        const int entry = 880, platOff = 12248;
        int relStart = Read(src, entry + 8), objSize = Read(src, entry + 12);
        Check(Read(src, entry) == 37 && objSize == 29552);
        byte[] blob = Slice(src, DataStart + relStart, DataStart + relStart + objSize);
        Check(Read(blob, 3556) == 16);
        byte[] extraNames = new byte[0];
        for (int i = 0; i < Names.Length; i++) extraNames = Join(extraNames, Name(Names[i]), Words(16 + i));
        int desc9End, desc11End;
        byte[] desc9 = MacDescriptor(blob, 6480, false, out desc9End);
        byte[] desc11 = MacDescriptor(blob, 6836, true, out desc11End);

        Check(Read(blob, platOff) == 2 && Read(blob, platOff + 4) == 14 && Read(blob, platOff + 8) == 15);
        int off0 = Read(blob, platOff + 16), off1 = Read(blob, platOff + 20);
        int clen0 = Read(blob, platOff + 28), clen1 = Read(blob, platOff + 32);
        int dlen0 = Read(blob, platOff + 40), dlen1 = Read(blob, platOff + 44);
        int blen = Read(blob, platOff + 48), blobStart = platOff + 52;
        Check(blen == clen0 + clen1);
        byte[] metalRaw = UnpackRaw(blob, blobStart + off0, clen0, dlen0);
        Check(Read(metalRaw, 0) == 16);
        byte[] table = Slice(metalRaw, 0, 132);
        for (int i = 0; i < 16; i++)
        {
            int pos = Read(metalRaw, 4 + i * 8);
            byte[] sub = Slice(metalRaw, pos, pos + Read(metalRaw, 8 + i * 8));
            if (i == 9 || i == 11) sub = MacDitherSubprogram(sub, i == 11);
            Put(table, 4 + i * 8, table.Length);
            Put(table, 8 + i * 8, sub.Length);
            table = Join(table, sub);
        }
        byte[] newMetalComp = PackRaw(table);
        byte[] glComp = Slice(blob, blobStart + off1, blobStart + off1 + clen1);
        int newBlen = newMetalComp.Length + glComp.Length;
        byte[] newTable = Words(2, 14, 15, 2, 0, newMetalComp.Length, 2, newMetalComp.Length, glComp.Length,
            2, table.Length, dlen1, newBlen);
        int oldEnd = blobStart + ((blen + 3) & ~3);
        return Append(src, entry, Join(Slice(blob, 0, 3556), Words(16 + Names.Length), Slice(blob, 3560, 3976),
            extraNames, Slice(blob, 3976, 6480), desc9, Slice(blob, desc9End, 6836), desc11,
            Slice(blob, desc11End, platOff), newTable, newMetalComp, glComp, new byte[(-newBlen) & 3],
            Slice(blob, oldEnd, blob.Length)));
    }

    public static void Build(string source, string destination)
    {
        byte[] input = File.ReadAllBytes(source);
        using (var sha = SHA256.Create())
        {
            string digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            byte[] output;
            string expected;
            if (digest == "DFF6FBF72AA00A0BBB2F1427A9F6C2D1F59EEA76788DD92F693581801CA0767E")
            {
                output = Dither(Ocean(input));
                expected = "2BEF315D798E27170A1D473F459639F9BA3DDEDE658EFA9A4B4DC174E3F4718F";
            }
            else if (digest == "7628CE7734BA41F0D6A7C012AFE66F8B38B6DF185878D4E502652BCD44276537")
            {
                output = MacDither(MacOcean(input));
                expected = "9FE5E86E96C7001499149803D915EFE9EA12B34F5E58CCDCB150D577E39AFA53";
            }
            else
            {
                throw new InvalidDataException("Unexpected shader layout for Obra Dinn 1.2.122.");
            }
            Check(BitConverter.ToString(sha.ComputeHash(output)).Replace("-", "") == expected);
            File.WriteAllBytes(destination, output);
        }
    }
}
