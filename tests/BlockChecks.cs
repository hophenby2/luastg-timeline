using System.Buffers.Binary;
using System.Runtime.InteropServices;
using LuaSTGTimeline.Services;

internal static class BlockChecks
{
    private static void Require(bool value,string message)
    {
        if(!value)throw new InvalidDataException(message);
    }

    // Independent, deterministic Lua worker fixture. Every word, including
    // signed zero and NaN payloads, must survive the codec without rounding.
    internal static async Task Run(CancellationToken token)
    {
        using var worker=new Worker();
        worker.Write("worker.lua","""
            local ffi=require('ffi')
            local c=dofile('codec.lua')
            local function fill(row,n,i,j)
                local p=ffi.cast('uint32_t*', row)
                for k=0,n-1 do p[k]=i*109+j*7+k end
                p[1]=0x80000000
                p[2]=0x7fc0beef
            end
            for i=1,131 do
                for j=1,1+i%19 do fill(c.rows:add(),15,i,j) end
                for j=1,i%11 do fill(c.draw:add(),11,i,j) end
                assert(c.commit(i,i%19,i%3==0 and '' or ('a\0b'..i),1))
            end
            assert(c.flush())
            for i=132,135 do
                c.rows:add()
                assert(c.commit(i,0,'',1))
            end
            assert(c.flush())
            """);
        await worker.Run(["fixture"],null,token);
        using var stream=new FileStream(worker.PathOf("test.frames"),FileMode.CreateNew,FileAccess.ReadWrite);
        var writer=new FrameBlocks();
        for(int i=0;i<6;i++)
            writer.Append(stream,File.ReadAllBytes(worker.PathOf("block"+i)),135,v=>Require(v==1,"metadata revision"));
        stream.Position=0;
        var index=new FrameBlocks();
        index.ReadIndex(stream,135);
        Require(index.Count==135,"frame count");
        var random=new Random(115);
        foreach(var i in Enumerable.Range(1,131).OrderBy(_=>random.Next()))
        {
            CheckRows(MemoryMarshal.AsBytes(index.Objects(stream,i-1)),i,1+i%19,15);
            CheckRows(MemoryMarshal.AsBytes(index.Drawing(stream,i-1)),i,i%11,11);
            var expected=i%3==0 ? [] : System.Text.Encoding.UTF8.GetBytes("a\0b"+i);
            Require(index.Parameters(stream,i-1).Span.SequenceEqual(expected),"parameter payload");
            Require(index.Bullets(i-1)==i%19,"density");
        }
        Require(index.Parameters(stream,131).IsEmpty && index.Drawing(stream,134).IsEmpty,"empty streams");
        var block=File.ReadAllBytes(worker.PathOf("block0"));
        var corrupt=(byte[])block.Clone();
        corrupt[32]^=1;
        Reject(()=>new FrameBlocks().Append(stream,corrupt,135,_=>{}));
        Reject(()=>new FrameBlocks().Append(stream,block.AsSpan(0,block.Length-1),135,_=>{}));
        int offset=32+32*16;
        for(int part=0;part<3;part++)
        {
            offset+=BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(16+4*part));
            corrupt=(byte[])block.Clone();
            corrupt[offset-1]^=1;
            var faulty=new FrameBlocks();
            faulty.Append(stream,corrupt,135,_=>{});
            if(part!=0)Require(faulty.Objects(stream,0).Length==2,"independent streams");
            Reject(()=>
            {
                if(part==0)faulty.Objects(stream,0);
                if(part==1)faulty.Parameters(stream,0);
                if(part==2)faulty.Drawing(stream,0);
            });
        }
        Console.WriteLine("PASS 32-frame boundaries, bit-exact random reads, missing streams and corruption");
    }

    private static void CheckRows(ReadOnlySpan<byte> data,int frame,int count,int words)
    {
        var values=MemoryMarshal.Cast<byte,uint>(data);
        Require(values.Length==count*words,"row length");
        for(int j=1;j<=count;j++)
            for(int k=0;k<words;k++)
            {
                uint expected=k switch {1=>0x80000000,2=>0x7fc0beef,_=>(uint)(frame*109+j*7+k)};
                Require(values[(j-1)*words+k]==expected,"record mismatch");
            }
    }

    private static void Reject(Action read)
    {
        try { read(); }
        catch(InvalidDataException){return;}
        throw new Exception("Corruption was not detected");
    }
}
