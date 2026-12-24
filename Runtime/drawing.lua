-- Bind the game's own image declarations and record each object's draw calls.
return function(env,codec,enabled)
    local assets={}; local images={}; local files={};local states={}
    local owner=0
    local used,revision={},0
    local function use(p)
        if enabled and not used[p.path] then
            used[p.path]=true
            revision=revision+1
        end
    end
    local function begin(id) owner=id end
    local function image(name) return assert(assets[name],'未注册贴图 '..tostring(name)) end
    local function texture(key,path) files[key]=path:gsub('\\','/') end
    local function sprite(name,key,x,y,w,h,a,b,rect)
        local p={name=name,path=assert(files[key],key),x=x,y=y,w=w,h=h,a=a or 0,b=b or 0,
                 rect=rect or false,cx=w/2,cy=h/2,scale=1,id=#images+1}
        assert(p.id<65536)
        assets[name]=p;images[p.id]=p
        return p
    end
    env.LoadTexture=texture
    env.LoadImage=sprite
    function env.CopyImage(name,prev)
        local p=image(prev)
        files[prev]=p.path
        sprite(name,prev,p.x,p.y,p.w,p.h,p.a,p.b,p.rect)
    end
    function env.LoadImageGroup(prefix,key,x,y,w,h,cols,rows,a,b,rect)
        for i=0,cols*rows-1 do
            sprite(prefix..(i+1),key,x+w*(i%cols),y+h*math.floor(i/cols),w,h,a,b,rect)
        end
    end
    function env.LoadAnimation(name,key,x,y,w,h,cols,rows,step,a,b,rect)
        local p=sprite(name,key,x,y,w,h,a,b,rect)
        p.frames,p.step={},step
        for i=0,cols*rows-1 do
            p.frames[i+1]=sprite(name..'@'..i,key,x+w*(i%cols),y+h*math.floor(i/cols),w,h,a,b,rect)
        end
    end
    function env.EnumRes2()
        local r={}
        for k in pairs(assets) do r[#r+1]=k end
        return r
    end
    function env.SetImageCenter(name,x,y)
        local p=image(name);p.cx,p.cy=x,y
        if p.frames then for _,v in ipairs(p.frames) do v.cx,v.cy=x,y end end
    end
    function env.SetImageScale(name,k)
        local p=image(name);p.scale=k
        if p.frames then for _,v in ipairs(p.frames) do v.scale=k end end
    end
    env.SetAnimationCenter,env.SetAnimationScale=env.SetImageCenter,env.SetImageScale
    local function byte(n) return math.max(0,math.min(255,math.floor(n+.5))) end
    local function color(a,r,g,b)
        if not r then return a end
        return ((byte(a)*256+byte(r))*256+byte(g))*256+byte(b)
    end
    env.Color=color
    function env.SetImageState(name,blend,a,r,g,b)
        local state=states[name] or {}
        if a then state.tint=color(a,r,g,b) end
        state.add=(blend=='mul+add' or blend=='add+add') and 1 or 0
        states[name]=state
    end
    env.SetAnimationState=env.SetImageState
    local function cmd(name,mode,ani)
        local p=image(name)
        if p.frames then p=p.frames[1+math.floor((ani or 0)/p.step)%#p.frames] end
        if not p.text then use(p) end
        local s=states[name]
        local d=codec.draw:add()
        d.owner,d.image,d.mode=owner,p.id,mode
        d.color,d.blend=s and s.tint or 0xffffffff,s and s.add or 0
        return d
    end
    local function render(name,x,y,rot,sx,sy,z,ani)
        local d=cmd(name,0,ani)
        d.x1,d.y1,d.x2,d.y2,d.x3,d.y3,d.x4,d.y4=x,y,rot or 0,sx or 1,sy or sx or 1,0,0,0
    end
    env.Render=render
    function env.RenderAnimation(name,ani,x,y,rot,sx,sy) render(name,x,y,rot,sx,sy,0,ani) end
    function env.RenderRect(name,l,r,b,t)
        local d=cmd(name,1)
        d.x1,d.y1,d.x2,d.y2,d.x3,d.y3,d.x4,d.y4=l,t,r,t,r,b,l,b
    end
    function env.Render4V(name,x,y,_,u,v,_,p,q,_,a,b)
        local d=cmd(name,1)
        d.x1,d.y1,d.x2,d.y2,d.x3,d.y3,d.x4,d.y4=x,y,u,v,p,q,a,b
    end
    -- The Solo drawings share the three masks declared in THlib/misc/misc.lua.
    texture('misc','THlib/misc/misc.png')
    sprite('white','misc',56,8,16,16)
    texture('particles','THlib/misc/particles.png')
    env.LoadImageGroup('parimg','particles',0,0,32,32,4,4)
    texture('player','THlib/player/reimu/reimu.png')
    env.LoadImageGroup('reimu_player','player',0,0,32,48,8,1,0,0)
    -- Text in the river encounter is drawn with the system CJK font.
    local letters={}
    function env.RenderTTF2(font,ch,x,y,size,tint)
        if not letters[ch] then
            local p=sprite('text:'..ch,'misc',0,0,1,1)
            p.text=ch;letters[ch]=p
        end
        local name=letters[ch].name
        env.SetImageState(name,'',tint)
        render(name,x,y,0,size,size)
    end
    local function describe()
        local list={}
        for i,p in ipairs(images) do
            list[i]={name=p.name,path=used[p.path] and p.path or '',x=p.x,y=p.y,w=p.w,h=p.h,cx=p.cx,cy=p.cy,
                scale=p.scale,text=p.text}
        end
        return list
    end
    return {count=function() return #images+revision end,image=image,use=use,begin=begin,describe=describe}
end
