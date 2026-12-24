-- The Solo model owns the data tables. Keep identity out of those tables, so
-- iteration, garbage collection and attack math are identical with probes off.
return function(env,opt,codec)
    local refs=setmetatable({},{__mode='k'})
    local events,frame,active,tracking={},0,2,false
    local serial=3
    local sources,files={},{}
    local function fileIndex(path)
        if not files[path] then
            sources[#sources+1]=path;files[path]=#sources
        end
        return files[path]
    end
    local function bind(obj,id,parent,line,path,born)
        local ref={id=id,parent=parent,born=born or frame,source=fileIndex(path),line=line}
        refs[obj]=ref
        return ref
    end
    local function source(info)
        return info.source:gsub('^@','')
    end
    local function scalar(v,depth,seen)
        local kind=type(v)
        if kind=='string' then return #v<=1024 and v or '<长字符串>' end
        if kind=='number' or kind=='boolean' then return v end
        if kind=='function' then
            local f=debug.getinfo(v,'S')
            return source(f)..':'..f.linedefined
        end
        if kind~='table' then return '<'..kind..'>' end
        local record=refs[v]
        if record then return '#'..record.id end
        if depth>=5 or v==env or seen[v] then return '<表引用>' end
        seen[v]=true
        local t,n={},0
        for k,x in pairs(v) do
            n=n+1
            if n>64 then t['…']='其余项省略';break end
            t[tostring(k)]=scalar(x,depth+1,seen)
        end
        return t
    end
    local function fields(b,skip)
        local out={}
        for k,v in pairs(b) do
            if not skip[k] then out[tostring(k)]=scalar(v,0,{}) end
        end
        return out
    end
    function env.__spawn(b)
        serial=serial+1
        local src,line='mod/GAME/solo/patterns.lua',8
        -- Prefer the caller's project line over the shared fan/aimed helper.
        for level=3,14 do
            local info=debug.getinfo(level,'Sl')
            if not info then break end
            local path=source(info)
            if path:find('mod/GAME/solo/',1,true) then
                src,line=path,info.currentline
                if not path:find('/patterns.lua',1,true) or line>34 then break end
            end
        end
        local r=bind(b,serial,active,line,src)
        if opt.params then
            r.init={x=b.x,y=b.y,style=b.style,color=b.color,v=b.v,a=b.a}
        end
    end
    function env.__track(b)
        active=b and assert(refs[b],'未知母弹').id or 2
    end
    local function cleanKey(k)
        return k~='_' and k:sub(1,1)~='(' and k~='E' and k~='env'
    end
    function env.__ava_record(line,depth,kind)
        if not tracking then return end
        local info=debug.getinfo(2,'Sf')
        local vars,up={},{}
        for i=1,100 do
            local k,v=debug.getlocal(2,i)
            if not k then break end
            if cleanKey(k) then vars[k]=scalar(v,0,{}) end
        end
        for i=1,64 do
            local k,v=debug.getupvalue(info.func,i)
            if not k then break end
            if cleanKey(k) and type(v)~='function' then up[k]=scalar(v,0,{}) end
        end
        local list=events[active] or {}
        assert(#list<16384,'帧内记录过多，请关闭循环采样')
        events[active]=list
        list[#list+1]={at=source(info)..':'..line,kind=kind,depth=depth,vars=vars,up=next(up) and up or nil}
    end
    local skip={object=true}
    local omit={live=true}
    local function record(lines,obj,attrs)
        if not opt.params and not opt.loops then return end
        local r=refs[obj]
        lines[#lines+1]=r.id..' '..r.parent..' '..codec.json({init=r.init,fields=attrs,events=events[r.id]})..'\n'
    end
    local function params(lines,obj,b,extra)
        local attrs
        if opt.params then
            attrs=extra or {}
            if b then
                attrs.solo_shot=fields(b,skip)
                attrs.img,attrs._a,attrs.layer=obj.img,obj._a,obj.layer
                attrs.hscale,attrs.vscale=obj.hscale,obj.vscale
                attrs.engine_vx,attrs.engine_vy=obj.vx,obj.vy
            end
        end
        record(lines,b or obj,attrs)
    end
    return {
        refs=refs,bind=bind,sources=sources,params=params,
        boss=function(s)
            if opt.params then
                local data=fields(s,omit);data.liveCount=#s.live
                return data
            end
        end,
        start=function(i) events={};frame=i;active=2;tracking=true end,
        stop=function() tracking=false end
    }
end
