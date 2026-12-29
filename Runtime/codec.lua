-- Binary blocks use little endian fields on both supported architectures.
local ffi=require('ffi')
ffi.cdef[[
void *tl_create(void);
void tl_free(void*);
size_t tl_bound(size_t);
uint32_t tl_checksum(const void*,size_t);
size_t tl_encode(void*,void*,size_t,uint8_t*,size_t,const uint32_t*,uint32_t,uint32_t);
typedef struct {
 int32_t id; float x,y,vx,vy,a,b,rot; int32_t timer;
 uint16_t name; uint8_t group,kind,color,flags; uint16_t image;
 int32_t parent, born, line; uint16_t source, pad;
} Entity;
typedef struct {
 int32_t owner; uint32_t color; uint16_t image; uint8_t mode,blend;
 float x1,y1,x2,y2,x3,y3,x4,y4;
} Paint;
]]
assert(ffi.sizeof('Entity')==60 and ffi.sizeof('Paint')==44)
local function read(path)
    local f=assert(io.open(path,'rb'))
    local s=f:read('*a'); f:close(); return s
end
local function publish(path,bytes)
    local f=assert(io.open(path..'.part','wb'))
    assert(f:write(bytes)); assert(f:close())
    assert(os.rename(path..'.part',path))
end
local escapes={['"']='\\"',['\\']='\\\\',['\n']='\\n',['\t']='\\t',['\r']='\\r'}
local function escape(c) return escapes[c] or string.format('\\u%04x',c:byte()) end
local function quote(s) return '"'..s:gsub('[%z\1-\31\\"]',escape)..'"' end
local function json(v)
    local k=type(v)
    if k=='number' then return math.abs(v)<math.huge and tostring(v) or 'null' end
    if k=='boolean' then return tostring(v) end
    if k=='string' then return quote(v) end
    if k~='table' then return 'null' end
    local a={}
    if v[1]~=nil then
        for i=1,#v do a[i]=json(v[i]) end
        return '['..table.concat(a,',')..']'
    end
    for name,x in pairs(v) do a[#a+1]=quote(tostring(name))..':'..json(x) end
    return '{'..table.concat(a,',')..'}'
end
local function array(ctype,max)
    local size=ffi.sizeof(ctype)
    local T=ffi.typeof(ctype..'[?]')
    local self={count=0,capacity=256,items=T(256)}
    function self:add()
        local n=self.count
        if n==self.capacity then
            assert(n<max,'单帧对象或绘制指令数过多')
            local t=T(n*2)
            ffi.copy(t,self.items,n*size)
            self.items,self.capacity=t,n*2
        end
        self.count=n+1
        return self.items[n]
    end
    return self
end
local rows,draw=array('Entity',65536),array('Paint',131072)
-- One native library is shared by the sampler and the desktop reader.
-- On Windows the DLL is next to luajit.exe, even for non-ASCII app paths.
local lib=ffi.load(ffi.os=='Windows' and 'lstgtimeline.dll' or assert(os.getenv('LSTG_CODEC')))
local ctx
local header=ffi.new('uint32_t[?]',8+32*4)
local counts=header+8
local bytes,chunk,frames,rawSize,first,revision=0,0,0,0,0,0
local objects,parameters,paints={},{},{}
local scratch,output,capacity=nil,nil,0
local function encode(parts,width)
    local src=table.concat(parts)
    if #src==0 then return '' end
    local bound=tonumber(lib.tl_bound(#src))
    assert(bound>0,'单个数据流超过 64 MiB')
    if bound>capacity then
        scratch=ffi.new('uint8_t[?]',bound)
        output=ffi.new('uint8_t[?]',bound)
        capacity=bound
    end
    ffi.copy(scratch,src,#src)
    if not ctx then
        local c=lib.tl_create()
        assert(c~=nil,'无法初始化 Zstandard')
        ctx=ffi.gc(c,lib.tl_free)
    end
    local n=tonumber(lib.tl_encode(ctx,output,capacity,scratch,#src,counts,frames,width))
    assert(n>0,'Zstandard 压缩失败')
    return ffi.string(output,n)
end
local function flush()
    if frames==0 then return true end
    local a,b,c=encode(objects,60),encode(parameters,1),encode(paints,44)
    local prefix=32+frames*16
    local size=prefix+#a+#b+#c
    if bytes+size>384*1024*1024 then return false end
    header[1],header[2],header[3]=first,frames,revision
    header[4],header[5],header[6],header[7]=#a,#b,#c,size
    header[0]=lib.tl_checksum(header+1,prefix-4)
    publish('block'..chunk,table.concat({ffi.string(header,prefix),a,b,c}))
    bytes,chunk,frames,rawSize=bytes+size,chunk+1,0,0
    objects,parameters,paints={},{},{}
    return true
end
local function commit(frame,bullets,params,rev)
    local size=60*rows.count+#params+44*draw.count
    if #params>64*1024*1024 then return false,'parameters' end
    -- Dense stages can emit a shorter block to keep working memory bounded.
    if frames>0 and rawSize+size>8*1024*1024 and not flush() then return false,'limit' end
    if frames==0 then first=frame end
    local i=frames*4
    counts[i],counts[i+1],counts[i+2],counts[i+3]=rows.count,bullets,#params,draw.count
    frames,rawSize,revision=frames+1,rawSize+size,rev
    objects[frames]=ffi.string(rows.items,rows.count*60)
    parameters[frames]=params
    paints[frames]=ffi.string(draw.items,draw.count*44)
    draw.count,rows.count=0,0
    if frames==32 and not flush() then return false,'limit' end
    return true
end
return {json=json,read=read,publish=publish,flush=flush,rows=rows,draw=draw,commit=commit}
