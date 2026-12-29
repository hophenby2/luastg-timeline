-- LuaJIT child process. Only the controller can access files and FFI.
local codec=dofile('codec.lua')
local command=arg[1]
local opt={id=tonumber(arg[2]),frames=tonumber(arg[3]),seed=tonumber(arg[4]),x=tonumber(arg[5]),y=tonumber(arg[6]),
    params=arg[7]=='1',loops=arg[8]=='1',paint=arg[9]=='1'}
local function clone(src)
    local dest={} for k,v in pairs(src) do dest[k]=v end return dest
end
local env={math=clone(math),string=clone(string),table=clone(table),
    pairs=pairs,ipairs=ipairs,next=next,select=select,assert=assert,error=error,
    tostring=tostring,tonumber=tonumber,type=type,unpack=unpack,pcall=pcall,
    int=math.floor,max=math.max,min=math.min}
env._G=env
env.string.dump=nil
function env.sin(a) return math.sin(math.rad(a)) end
function env.cos(a) return math.cos(math.rad(a)) end
local function evaluate(path,text)
    assert(text:byte(1)~=27,'仅支持 Lua 源文件')
    local f=assert(loadstring(text,'@'..path))
    setfenv(f,env)
    return f()
end
function env.dofile(path)
    assert(path:match('^mod/GAME/solo/[%w_/]+%.lua$') or path=='mod/GAME/solo.lua','非法模块路径')
    return evaluate(path,codec.read(path))
end
local catalog=env.dofile('mod/GAME/solo/catalog.lua')
local metadata={}
for _,fight in ipairs(catalog.fights) do
    for _,p in ipairs(fight.phases) do
        local phase={id=p.id,title=fight.title,key=fight.key,name=p.name,
            normal=p.normal or false,seconds=p.seconds,attack=p.attack,delay=p.normal and 30 or 60}
        metadata[#metadata+1]=phase
        if p.id==opt.id then opt.phase=phase end
    end
end
if command=='list' then
    codec.publish('catalog.json',codec.json(metadata))
    return
end
assert(opt.phase,'所选阶段不在当前目录中')
env.__selected_key=opt.phase.key
env.__selected_id=opt.id
math.randomseed(opt.seed)
local inspect=dofile('inspect.lua')(env,opt,codec)
local art=dofile('drawing.lua')(env,codec,opt.paint)
function env.__paint(shot)
    art.begin(shot and inspect.refs[shot] and inspect.refs[shot].id or 3)
end
local stage={group={New=function()end,AddStage=function()return {}end},current_stage={}}
env.stage,env.stage_selects=stage,{}
env.lstg={var={}}
env.GROUP,env.LAYER={GHOST=0},{BG=-700,ENEMY_BULLET=-200}
env.object={RawDel=function(o)o.removed=true end}
env.ran={Int=function(_,a,b)return math.random(a,b)end,Float=function(_,a,b)return a+(b-a)*math.random()end}
env.Class=function(base,definition)local c=definition or {};c.base=base;return c end
env.Forbid=function(n,a,b)return math.max(a,math.min(b,n))end
env.SetAttr=function(o,k,v)o[k]=v end
env.IsValid=function(o)return o and not o.removed end
env.PlaySound=function()end
env.SetViewMode=function()end
env.boss={ui={},card={},
    init=function(o)o.ui={};o._bosssys={aura={}} end,render=function()end}
env._editor_boss={}
env.boss.card.New=function(name,t1,t2,t3,hp)return {name=name,t1=t1,t2=t2,t3=t3,hp=hp}end
local selected
env.boss.card.add=function(group,level,name,id)
    local actor=assert(env._editor_boss[group[1][2]..level])
    local card=group[1][1]
    actor.cards[#actor.cards+1]=card
    if id==opt.id then selected={actor=actor,card=card} end
end
evaluate('THlib/bullet/bulletStyle.lua',codec.read('bulletStyle.lua'))
local bullet=codec.read('bullet.lua')
local cut=assert(bullet:find('function bullet:SetLayer',1,true),'bullet.lua 不是兼容的 Solo 版本')
evaluate('THlib/bullet/bullet.lua',bullet:sub(1,cut-1))
local types,labels={},{}
local function nameID(name)
    if not types[name] then labels[#labels+1]=name;types[name]=#labels end
    return types[name]
end
local function make(class,data)
    local o={class=class,hscale=1,vscale=1,timer=0,ani=0,dmgt=0,hide=false,x=0,y=0}
    class.init(o,data)
    return o
end
env.New=make
local solo=env.dofile('mod/GAME/solo.lua')
local actor,card=selected.actor,selected.card
local scene=stage.current_stage
local cleanup=actor.prepare_practice(scene)
local boss=make(actor,{card})
local bg=scene.solo_bg
local player={x=opt.x,y=opt.y}
env.player=player
-- The sampled clock starts at card.init, after the entrance tween.
boss.x,boss.y=0,116
card.init(boss)
local state=assert(boss.solo_state)
local source=debug.getinfo(state.attack,'S')
local bossref=inspect.bind(boss,2,0,source.linedefined,source.source:sub(2),1)
inspect.refs[state]=bossref
inspect.bind(player,1,0,0,'',1)
inspect.bind(bg,3,0,64,'mod/GAME/solo.lua',1)
local function emit(o,kind,name,timer,ref)
    local row=codec.rows:add()
    row.id,row.name,row.kind=ref.id,nameID(name),kind
    row.timer,row.group,row.color=timer,o.group or 0,o._index or 0
    row.x,row.y,row.rot=o.x,o.y,o.rot or 0
    row.vx,row.vy=ref.x and o.x-ref.x or 0,ref.y and o.y-ref.y or 0
    ref.x,ref.y=o.x,o.y
    local spr=o.img and art.image(o.img)
    if spr then art.use(spr) end
    row.image=spr and spr.id or 0
    row.a,row.b=o.a or (spr and spr.a) or 0,o.b or (spr and spr.b) or 0
    row.flags=(o.colli and 1 or 0)+(o.rect and 2 or 0)+(o.hide and 4 or 0)
    row.parent,row.born,row.line,row.source=ref.parent,ref.born,ref.line,ref.source
    row.pad=0
end
local revision,last=0,''
local function describe()
    local stamp=#labels..':'..#inspect.sources..':'..art.count()
    if stamp==last then return end
    last=stamp
    revision=revision+1
    codec.publish('meta'..revision,codec.json({labels=labels,images=art.describe(),sources=inspect.sources}))
end
local function byLayer(a,b)
    if a.layer==b.layer then return inspect.refs[a.solo_shot].id<inspect.refs[b.solo_shot].id end
    return a.layer<b.layer
end
local frames=math.min(opt.frames,math.ceil(opt.phase.seconds*60))
local reason=frames<opt.phase.seconds*60 and 'frames' or 'end'
for i=1,frames do
    local lines,queue={},{}
    inspect.start(i)
    boss.ani,boss.timer,bg.timer=i-1,i-1,i-1+52
    card.frame(boss)
    inspect.stop()
    player.img='reimu_player'..(1+math.floor((i-1)/8)%8)
    emit(boss,2,solo.byKey[opt.phase.key].name,i-1,bossref)
    emit(player,1,'自机',i-1,inspect.refs[player])
    emit(bg,5,'背景',bg.timer,inspect.refs[bg])
    inspect.params(lines,boss,nil,{solo_state=inspect.boss(state),solo_delay=boss.solo_delay,hp=card.hp,ani=boss.ani,vx=boss.vx,vy=boss.vy})
    inspect.params(lines,player,nil,{img=player.img})
    inspect.params(lines,bg,nil,{key=bg.key,final=bg.final,layer=bg.layer})
    if opt.paint then
        art.begin(3);bg.class.render(bg)
        art.begin(2);actor.render(boss)
        art.begin(1);env.Render(player.img,player.x,player.y)
    end
    for _,b in ipairs(state.live) do
        local o=assert(b.object,'弹体未绑定到 Shot')
        o.timer,o.ani=b.age,b.age
        o.class.frame(o)
        emit(o,3,b.style,b.age,assert(inspect.refs[b]))
        inspect.params(lines,o,b)
        if opt.paint then queue[#queue+1]=o end
    end
    if opt.paint then
        table.sort(queue,byLayer)
        for _,o in ipairs(queue) do
            art.begin(inspect.refs[o.solo_shot].id)
            o.class.render(o)
        end
    end
    describe()
    local ok,why=codec.commit(i,#state.live,table.concat(lines),revision)
    if not ok then reason=why;break end
end
if reason~='limit' and not codec.flush() then reason='limit' end
-- Publish a final manifest after all names and source paths are known.
local f=assert(io.open('metadata.json','wb'))
f:write(codec.json({labels=labels,images=art.describe(),sources=inspect.sources,reason=reason}))
f:close()
card.del(boss)
cleanup()
