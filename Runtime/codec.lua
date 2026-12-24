-- Binary blocks use little endian fields on both supported architectures.
local ffi=require('ffi')
ffi.cdef[[
unsigned long compressBound(unsigned long);
int compress2(unsigned char*, unsigned long*, const void*, unsigned long, int);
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
local z=ffi.load(ffi.os=='Windows' and 'ava-zlib' or 'z')
local buf,cap=nil,0
local length=ffi.new('unsigned long[1]')
local function pack(data,n)
    if n==0 then return '' end
    local bound=tonumber(z.compressBound(n))
    if cap<bound then buf=ffi.new('uint8_t[?]',bound);cap=bound end
    length[0]=cap
    assert(z.compress2(buf,length,data,n,1)==0,'压缩失败')
    return ffi.string(buf,tonumber(length[0]))
end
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
local header=ffi.new('int32_t[8]')
local bytes,parts,chunk=0,{},0
local function flush()
    if #parts==0 then return end
    publish('block'..chunk,table.concat(parts))
    chunk=chunk+1;parts={}
end
local function commit(frame,bullets,params,revision)
    local packed=pack(params,#params)
    local cmds=pack(draw.items,draw.count*44)
    local size=32+60*rows.count+#packed+#cmds
    if bytes+size>384*1024*1024 then return false end
    bytes=bytes+size
    header[0],header[1],header[2],header[3]=frame,rows.count,bullets,draw.count
    header[4],header[5],header[6],header[7]=#packed,#params,#cmds,revision
    parts[#parts+1]=ffi.string(header,32)..ffi.string(rows.items,60*rows.count)..packed..cmds
    draw.count,rows.count=0,0
    if frame==1 or frame%24==0 or size>1024*1024 then flush() end
    return true
end
return {json=json,read=read,publish=publish,flush=flush,rows=rows,draw=draw,commit=commit}
