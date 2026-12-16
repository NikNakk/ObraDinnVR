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
        using var buffer = new MemoryStream();
        foreach (byte[] part in pieces) buffer.Write(part, 0, part.Length);
        return buffer.ToArray();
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
        using var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".cso");
        using var output = new MemoryStream();
        input.CopyTo(output);
        byte[] bytes = output.ToArray();
        Check(Read(bytes, 0) == 0x43425844 && Read(bytes, 24) == bytes.Length);
        return bytes;
    }

    // One raw LZ4 block per D3D11 program table. New blocks use a literal run.
    static byte[] Unpack(byte[] src, int at, int count, int size)
    {
        Check(Read(src,at)==count && Read(src,at+4)==1 && Read(src,at+8)==size && Read(src,at+12)==count);
        int p = at+16, end = p+count, j = 0;
        byte[] data = new byte[size];
        int Length(int n)
        {
            if (n == 15)
            {
                int extra;
                do { extra = src[p++]; n += extra; } while (extra==255);
            }
            return n;
        }
        while (p<end)
        {
            int flags = src[p++];
            int n = Length(flags >> 4);
            Buffer.BlockCopy(src,p,data,j,n);
            p += n;
            j += n;
            if (p==end) break;
            int distance = src[p] + (src[p+1]<<8);
            p += 2;
            Check(distance>0 && distance<=j);
            for (int i=Length(flags&15)+4;i>0;--i,++j) data[j]=data[j-distance];
        }
        Check(j==size && p==end);
        return data;
    }

    static byte[] Pack(byte[] data)
    {
        using var blob = new MemoryStream();
        blob.WriteByte(0xf0);
        int n = data.Length-15;
        for (;n>=255;n-=255) blob.WriteByte(255);
        blob.WriteByte((byte)n);
        blob.Write(data,0,data.Length);
        int count = (int)blob.Length;
        return Join(Words(count,1,data.Length,count),blob.ToArray(),new byte[(-count)&3]);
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

    public static void Build(string source, string destination)
    {
        byte[] input = File.ReadAllBytes(source);
        using var sha = SHA256.Create();
        Check(BitConverter.ToString(sha.ComputeHash(input)).Replace("-","") ==
              "DFF6FBF72AA00A0BBB2F1427A9F6C2D1F59EEA76788DD92F693581801CA0767E");
        byte[] output = Dither(Ocean(input));
        Check(BitConverter.ToString(sha.ComputeHash(output)).Replace("-","") ==
              "2BEF315D798E27170A1D473F459639F9BA3DDEDE658EFA9A4B4DC174E3F4718F");
        File.WriteAllBytes(destination,output);
    }
}
