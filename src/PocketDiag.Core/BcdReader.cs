using System.Text;
namespace PocketDiag.Core;

// Restricted reader for a clean REGF hive. No mounting, transaction replay or repair.
// Only a fixed key path and the small Element values of Boot Manager are traversed.
public sealed class BcdReader
{
    private readonly byte[] data;
    private int budget;
    private BcdReader(byte[] bytes) => data = bytes;

    public static BcdReader Open(Stream file)
    {
        long length=file.Length;
        if (length is < 8192 or > 8*1024*1024) throw new InvalidDataException();
        var data = new byte[length];
        file.ReadExactly(data);
        if (!data.AsSpan(0,4).SequenceEqual("regf"u8) || Int(data,4) != Int(data,8) ||
            !data.AsSpan(4096,4).SequenceEqual("hbin"u8)) throw new InvalidDataException();
        return new(data);
    }

    private static int Int(ReadOnlySpan<byte> b,int offset) => BitConverter.ToInt32(b[offset..]);
    private static ushort Short(ReadOnlySpan<byte> b,int offset) => BitConverter.ToUInt16(b[offset..]);
    private ReadOnlySpan<byte> Cell(int offset,int min)
    {
        if (--budget < 0 || offset < 0 || offset > data.Length-4100 || offset%8 != 0)
            throw new InvalidDataException();
        int address = 4096 + offset;
        int size = Int(data,address);
        if (size > -4-min || size < address-data.Length) throw new InvalidDataException();
        return data.AsSpan(address+4,-size-4);
    }

    private static string Name(ReadOnlySpan<byte> record,int start,int length,bool ascii)
    {
        if (length > 512 || start+length > record.Length) throw new InvalidDataException();
        return (ascii ? Encoding.ASCII : Encoding.Unicode).GetString(record.Slice(start,length));
    }

    private int Child(int index,string name,int depth)
    {
        if (depth > 3) throw new InvalidDataException();
        var list = Cell(index,4);
        bool nested = list.StartsWith("ri"u8);
        int stride = list.StartsWith("lf"u8) || list.StartsWith("lh"u8) ? 8 :
            nested || list.StartsWith("li"u8) ? 4 : throw new InvalidDataException();
        int count = Short(list,2);
        if (count > 4096 || list.Length < 4+stride*count) throw new InvalidDataException();
        for (int i=0; i<count; ++i)
        {
            int offset = Int(list,4+i*stride);
            if (nested)
            {
                int sub = Child(offset,name,depth+1);
                if (sub >= 0) return sub;
                continue;
            }
            var node = Cell(offset,76);
            if (!node.StartsWith("nk"u8)) throw new InvalidDataException();
            string key = Name(node,76,Short(node,72),(Short(node,2)&32) != 0);
            if (name.Equals(key,StringComparison.OrdinalIgnoreCase)) return offset;
        }
        return -1;
    }

    public byte[]? Element(string path)
    {
        budget = 8192;
        var node = Cell(Int(data,36),76);
        foreach (string key in path.Split('\\'))
        {
            if (!node.StartsWith("nk"u8)) throw new InvalidDataException();
            if (Int(node,20) == 0) return null;
            int id = Child(Int(node,28),key,0);
            if (id < 0) return null;
            node = Cell(id,76);
        }
        int count = Int(node,36);
        if (count is < 1 or > 128) return null;
        var values = Cell(Int(node,40),count*4);
        for (int i=0; i<count; ++i)
        {
            var value = Cell(Int(values,i*4),20);
            if (!value.StartsWith("vk"u8)) throw new InvalidDataException();
            if (!Name(value,20,Short(value,2),(Short(value,16)&1)!=0).Equals("Element",StringComparison.OrdinalIgnoreCase)) continue;
            int n = Int(value,4);
            if (n is <= 0 or > 4096) return null;
            return Cell(Int(value,8),n)[..n].ToArray();
        }
        return null;
    }
}
