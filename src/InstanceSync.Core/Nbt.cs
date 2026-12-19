using System.IO.Compression;
using System.Text;

namespace InstanceSync.Core;

public enum NbtType : byte
{
    End = 0, Byte = 1, Short = 2, Int = 3, Long = 4, Float = 5, Double = 6,
    ByteArray = 7, String = 8, List = 9, Compound = 10, IntArray = 11, LongArray = 12,
}

public abstract class NbtTag
{
    public abstract NbtType Type { get; }
    public abstract NbtTag Clone();
}

/// <summary>Any tag that is not a list or compound. <see cref="Value"/> holds the .NET value.</summary>
public sealed class NbtValue(NbtType type, object value) : NbtTag
{
    public override NbtType Type { get; } = type;
    public object Value { get; set; } = value;
    public override NbtTag Clone() => new NbtValue(Type, Value is Array a ? a.Clone() : Value);
    public static NbtValue Str(string s) => new(NbtType.String, s);
    public static NbtValue Byte(byte b) => new(NbtType.Byte, b);
}

public sealed class NbtList(NbtType elementType) : NbtTag
{
    public override NbtType Type => NbtType.List;
    public NbtType ElementType { get; set; } = elementType;
    public List<NbtTag> Items { get; } = [];
    public override NbtTag Clone()
    {
        var l = new NbtList(ElementType);
        foreach (var t in Items) l.Items.Add(t.Clone());
        return l;
    }
}

/// <summary>Compound tag that keeps the original order of its entries.</summary>
public sealed class NbtCompound : NbtTag
{
    public override NbtType Type => NbtType.Compound;
    public List<KeyValuePair<string, NbtTag>> Entries { get; } = [];

    public NbtTag? this[string name]
    {
        get => Entries.FirstOrDefault(e => e.Key == name).Value;
        set
        {
            var i = Entries.FindIndex(e => e.Key == name);
            if (value == null) { if (i >= 0) Entries.RemoveAt(i); return; }
            if (i >= 0) Entries[i] = new(name, value); else Entries.Add(new(name, value));
        }
    }

    public string? GetString(string name) => this[name] is NbtValue { Type: NbtType.String } v ? (string)v.Value : null;
    public byte? GetByte(string name) => this[name] is NbtValue { Type: NbtType.Byte } v ? (byte)v.Value : null;

    public override NbtTag Clone()
    {
        var c = new NbtCompound();
        foreach (var e in Entries) c.Entries.Add(new(e.Key, e.Value.Clone()));
        return c;
    }
}

/// <summary>Minimal reader/writer for Minecraft's NBT format (big endian, Java "modified UTF-8").</summary>
public static class NbtIO
{
    public static NbtCompound Read(byte[] data, out string rootName)
    {
        if (data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            data = ms.ToArray();
        }
        var r = new Reader(data);
        var type = (NbtType)r.U8();
        if (type != NbtType.Compound) throw new InvalidDataException("NBT root is not a compound");
        rootName = r.Utf();
        return (NbtCompound)r.Payload(NbtType.Compound, 0);
    }

    public static byte[] Write(NbtCompound root, string rootName = "", bool gzip = false)
    {
        var ms = new MemoryStream();
        var w = new Writer(ms);
        w.U8((byte)NbtType.Compound);
        w.Utf(rootName);
        w.Payload(root);
        var bytes = ms.ToArray();
        if (!gzip) return bytes;
        var outMs = new MemoryStream();
        using (var gz = new GZipStream(outMs, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(bytes);
        return outMs.ToArray();
    }

    sealed class Reader(byte[] d)
    {
        int _p;

        public byte U8() => d[_p++];
        public short I16() { var v = (short)((d[_p] << 8) | d[_p + 1]); _p += 2; return v; }
        public int I32() { var v = (d[_p] << 24) | (d[_p + 1] << 16) | (d[_p + 2] << 8) | d[_p + 3]; _p += 4; return v; }
        public long I64() { long hi = (uint)I32(); long lo = (uint)I32(); return (hi << 32) | lo; }

        public string Utf()
        {
            int len = (ushort)I16();
            var end = _p + len;
            var sb = new StringBuilder(len);
            while (_p < end)
            {
                int a = d[_p++];
                if ((a & 0x80) == 0) sb.Append((char)a);
                else if ((a & 0xE0) == 0xC0) { int b = d[_p++]; sb.Append((char)(((a & 0x1F) << 6) | (b & 0x3F))); }
                else { int b = d[_p++], c = d[_p++]; sb.Append((char)(((a & 0x0F) << 12) | ((b & 0x3F) << 6) | (c & 0x3F))); }
            }
            return sb.ToString();
        }

        public NbtTag Payload(NbtType t, int depth)
        {
            if (depth > 512) throw new InvalidDataException("NBT too deep");
            switch (t)
            {
                case NbtType.Byte: return new NbtValue(t, U8());
                case NbtType.Short: return new NbtValue(t, I16());
                case NbtType.Int: return new NbtValue(t, I32());
                case NbtType.Long: return new NbtValue(t, I64());
                case NbtType.Float: return new NbtValue(t, BitConverter.Int32BitsToSingle(I32()));
                case NbtType.Double: return new NbtValue(t, BitConverter.Int64BitsToDouble(I64()));
                case NbtType.ByteArray:
                {
                    var n = I32(); var a = new byte[n]; Array.Copy(d, _p, a, 0, n); _p += n;
                    return new NbtValue(t, a);
                }
                case NbtType.String: return new NbtValue(t, Utf());
                case NbtType.List:
                {
                    var et = (NbtType)U8(); var n = I32();
                    var l = new NbtList(et);
                    for (int i = 0; i < n; i++) l.Items.Add(Payload(et, depth + 1));
                    return l;
                }
                case NbtType.Compound:
                {
                    var c = new NbtCompound();
                    while (true)
                    {
                        var ct = (NbtType)U8();
                        if (ct == NbtType.End) break;
                        var name = Utf();
                        c.Entries.Add(new(name, Payload(ct, depth + 1)));
                    }
                    return c;
                }
                case NbtType.IntArray:
                {
                    var n = I32(); var a = new int[n];
                    for (int i = 0; i < n; i++) a[i] = I32();
                    return new NbtValue(t, a);
                }
                case NbtType.LongArray:
                {
                    var n = I32(); var a = new long[n];
                    for (int i = 0; i < n; i++) a[i] = I64();
                    return new NbtValue(t, a);
                }
                default: throw new InvalidDataException($"Unknown NBT tag {t}");
            }
        }
    }

    sealed class Writer(Stream s)
    {
        public void U8(byte b) => s.WriteByte(b);
        public void I16(short v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        public void I32(int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
        public void I64(long v) { I32((int)(v >> 32)); I32((int)v); }

        public void Utf(string str)
        {
            var buf = new List<byte>(str.Length);
            foreach (var ch in str)
            {
                if (ch >= 0x01 && ch <= 0x7F) buf.Add((byte)ch);
                else if (ch <= 0x7FF) { buf.Add((byte)(0xC0 | (ch >> 6))); buf.Add((byte)(0x80 | (ch & 0x3F))); }
                else { buf.Add((byte)(0xE0 | (ch >> 12))); buf.Add((byte)(0x80 | ((ch >> 6) & 0x3F))); buf.Add((byte)(0x80 | (ch & 0x3F))); }
            }
            if (buf.Count > 65535) throw new InvalidDataException("NBT string too long");
            I16((short)buf.Count);
            foreach (var b in buf) s.WriteByte(b);
        }

        public void Payload(NbtTag tag)
        {
            switch (tag)
            {
                case NbtCompound c:
                    foreach (var e in c.Entries)
                    {
                        U8((byte)e.Value.Type);
                        Utf(e.Key);
                        Payload(e.Value);
                    }
                    U8(0);
                    break;
                case NbtList l:
                    var et = l.Items.Count > 0 ? l.Items[0].Type : l.ElementType;
                    U8((byte)et);
                    I32(l.Items.Count);
                    foreach (var t in l.Items) Payload(t);
                    break;
                case NbtValue v:
                    switch (v.Type)
                    {
                        case NbtType.Byte: U8(Convert.ToByte(v.Value)); break;
                        case NbtType.Short: I16(Convert.ToInt16(v.Value)); break;
                        case NbtType.Int: I32(Convert.ToInt32(v.Value)); break;
                        case NbtType.Long: I64(Convert.ToInt64(v.Value)); break;
                        case NbtType.Float: I32(BitConverter.SingleToInt32Bits(Convert.ToSingle(v.Value))); break;
                        case NbtType.Double: I64(BitConverter.DoubleToInt64Bits(Convert.ToDouble(v.Value))); break;
                        case NbtType.ByteArray: { var a = (byte[])v.Value; I32(a.Length); s.Write(a); break; }
                        case NbtType.String: Utf((string)v.Value); break;
                        case NbtType.IntArray: { var a = (int[])v.Value; I32(a.Length); foreach (var x in a) I32(x); break; }
                        case NbtType.LongArray: { var a = (long[])v.Value; I32(a.Length); foreach (var x in a) I64(x); break; }
                    }
                    break;
            }
        }
    }
}
