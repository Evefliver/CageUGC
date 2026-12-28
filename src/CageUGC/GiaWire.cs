using System.Buffers.Binary;
using System.Text;
using static CageUGC.GraphPlan;

namespace CageUGC;

// A bounded wire-format reader for a single exported graph. Unknown fields
// are opaque and copied byte-for-byte when building a separate candidate.
internal sealed class GiaWire
{
    internal readonly record struct Field(int Number,int Wire,ulong Value,ReadOnlyMemory<byte> Body,ReadOnlyMemory<byte> Raw)
    {
        internal GiaWire Message()=>Wire==2?new(Body):throw Bad("GIA 消息字段类型不符。");
        internal int NumberValue()=>Wire==0&&Value<=int.MaxValue?(int)Value:throw Bad("GIA 整数字段越界。");
        internal string Text()=>Wire==2&&Body.Length<=65536?new UTF8Encoding(false,true).GetString(Body.Span):throw Bad("字符串字段越界。");
    }
    private readonly List<Field> fields=[];
    internal GiaWire(ReadOnlyMemory<byte> bytes)
    {
        int at=0;
        var span=bytes.Span;
        while(at<span.Length)
        {
            if(fields.Count>=16384)throw Bad("GIA 单条记录过大。");
            int start=at;
            ulong tag=Var(span,ref at);
            if(tag<8 || tag>uint.MaxValue)throw Bad("GIA 标记无效。");
            int kind=(int)(tag&7);
            ulong value=0;
            int length=0;
            switch(kind)
            {
                case 0:value=Var(span,ref at);break;
                case 1:length=8;break;
                case 2:
                    ulong n=Var(span,ref at);
                    if(n>16777216)throw Bad("GIA 字段过大。");
                    length=(int)n;
                    break;
                case 5:length=4;break;
                default:throw Bad("GIA 包含未支持的字段类型。");
            }
            if(length>span.Length-at)throw Bad("GIA 字段被截断。");
            var body=bytes.Slice(at,length);
            at+=length;
            fields.Add(new((int)(tag>>3),kind,value,body,bytes.Slice(start,at-start)));
        }
    }
    private static ulong Var(ReadOnlySpan<byte> bytes,ref int at)
    {
        ulong result=0;
        for(int pos=0;pos<70;pos+=7)
        {
            if(at>=bytes.Length)break;
            byte n=bytes[at++];
            if(pos==63 && n>1)break;
            result|=(ulong)(n&127)<<pos;
            if(n<128)return result;
        }
        throw Bad("GIA 变长整数无效。");
    }
    internal IEnumerable<Field> All(int id)=>fields.Where(p=>p.Number==id);
    internal Field? Optional(int id)
    {
        var found=All(id).Take(2).ToArray();
        if(found.Length>1)throw Bad($"GIA 单值字段 {id} 重复。");
        return found.Length==1?found[0]:null;
    }
    internal Field One(int id)=>Optional(id)??throw Bad($"缺少 GIA 字段 {id}。");
    internal GiaWire Child(int id)=>One(id).Message();
    internal int Int(int id,int fallback=0)=>Optional(id)?.NumberValue()??fallback;
    internal double Position(int id)
    {
        var f=Optional(id);
        if(f==null)return 0;
        if(f.Value.Wire!=5)throw Bad("节点位置字段无效。");
        float n=BinaryPrimitives.ReadSingleLittleEndian(f.Value.Body.Span);
        if(!float.IsFinite(n)||Math.Abs(n)>1000000)throw Bad("节点位置越界。");
        return n;
    }
    internal static GiaWire Open(ReadOnlyMemory<byte> raw)
    {
        if(raw.Length<24||raw.Length>16777216)throw Bad("仅支持 16 MiB 以内的单图 GIA。");
        int Read(int offset)=>BinaryPrimitives.ReadInt32BigEndian(raw.Span[offset..]);
        if(Read(0)!=raw.Length-4||Read(4)!=1||Read(8)!=806||Read(12)!=3||Read(16)!=raw.Length-24||
            Read(raw.Length-4)!=1657)throw Bad("GIA 外层长度或文件标识不符。");
        return new(raw.Slice(20,raw.Length-24));
    }
    internal static byte[] Wrap(byte[] body)
    {
        byte[] raw=new byte[checked(body.Length+24)];
        void Write(int offset,int n)=>BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(offset),n);
        Write(0,raw.Length-4);Write(4,1);Write(8,806);Write(12,3);Write(16,body.Length);Write(raw.Length-4,1657);
        body.CopyTo(raw,20);return raw;
    }
    private static void Put(Stream stream,ulong n)
    {
        while(n>=128){stream.WriteByte((byte)(n|128));n>>=7;}
        stream.WriteByte((byte)n);
    }
    internal static byte[] Scalar(int id,int n)
    {
        if(id<1||n<0)throw Bad("GIA 编号无效。");
        using var stream=new MemoryStream();
        Put(stream,(ulong)id<<3);Put(stream,(ulong)n);
        return stream.ToArray();
    }
    internal static byte[] Block(int id,ReadOnlySpan<byte> value)
    {
        using var stream=new MemoryStream();
        Put(stream,((ulong)id<<3)|2);Put(stream,(ulong)value.Length);stream.Write(value);
        return stream.ToArray();
    }
    internal byte[] Map(int id,Func<Field,byte[]> rewrite)
    {
        using var stream=new MemoryStream();
        foreach(var field in fields)
        {
            if(field.Number==id)stream.Write(Block(id,rewrite(field)));
            else stream.Write(field.Raw.Span);
        }
        return stream.ToArray();
    }
}
