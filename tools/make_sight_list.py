# Writes Client/SightList.cs: which sights fit every build in Client/GunList.cs, and how they are put on.
# Usage: python tools/make_sight_list.py C:/SPT
import json,os,re,sys
from functools import lru_cache
D=(sys.argv[1] if len(sys.argv)>1 else 'C:/SPT')+'/SPT_Runtime/SPT_Data/database/'
HERE=os.path.join(os.path.dirname(os.path.abspath(__file__)),'..','Client')
items=json.load(open(D+'templates/items.json',encoding='utf-8'))
loc=json.load(open(D+'locales/global/en.json',encoding='utf-8'))
presets=json.load(open(D+'globals.json',encoding='utf-8'))['ItemPresets']
guns=re.findall(r'new\((\d), "([^"]+)", "(\w+)", "(\w+)", "\w+", "\w+", \d+, (true|false)',open(os.path.join(HERE,'GunList.cs'),encoding='utf-8').read())
COLLIMATOR,COMPACT,ASSAULT,OPTIC,SPECIAL,IRON='55818ad54bdc2ddc698b4569','55818acf4bdc2dde698b456b','55818add4bdc2d5b648b456f','55818ae44bdc2dde698b456c','55818aeb4bdc2ddc698b456a','55818ac54bdc2d5b648b456e'
MOUNT='55818b224bdc2dde698b456f'
SHORT,MEDIUM={COLLIMATOR,COMPACT},{ASSAULT,OPTIC}
# Iron sights that would stand in front of a red dot, some of them even when they are folded.
TALL={'5ae30bad5acfc400185c2dc4','55d5f46a4bdc2d1b198b4567','5bc09a18d4351e003562b68e','5c18b9192e2216398b5a8104','5c1780312e221602b66cc189',
      '5fc0fa957283c4046c58147e','5bb20e49d4351e3bac1212de','5beec9450db83400970084fd','649ec2da59cbb3c813042dca','5dfa3d7ac41b2312ea33362a',
      '5894a81786f77427140b8347','5ba26b17d4351e00367f9bdd','6231670f0b8aa5472d060095','623166e08c43374ca1567195'}
# Builds with a laser box on top that would fill a whole red dot.
LASERS={'544909bb4bdc2d6f028b4577','5c06595c0db834001a66af6c'}
CROWDED={'5a8ae73886f7747b2e6e1416','671b88b14e3838e4370ff5b8','671b88c4d14a58a85b09d845','6287549856af630b0f672cc4','628753bba4a8431af4739d3b'}
name=lambda i: loc.get(i+' ShortName') or items[i]['_name']
parent=lambda i: items[i]['_parent']
conflicts=lambda i: set(items[i]['_props'].get('ConflictingItems') or [])
slots=lambda i: {s['_name']:s for s in items[i]['_props'].get('Slots') or []}
@lru_cache(None)
def takes(tpl,slot):
    return frozenset(x for f in slots(tpl)[slot]['_props'].get('filters',[]) for x in f.get('Filter',[]))
def zoom(i):
    z=sorted({v for group in items[i]['_props'].get('Zooms') or [[1]] for v in group})
    return z
# The best known first. Two different ones are offered.
RED=['58491f3324597764bc48fa02','58d399e486f77442e0016fe7','57ae0171245977343c27bfcf','5c0505e00db834001b735073','57486e672459770abd687134','5947db3f86f77447880cf76f','591c4efa86f7741030027726','570fd79bd2720bc7458b4583','5c7d55de2e221644f31bff68','61657230d92c473c770213d7','5a32aa8bc4a2826c6e06d737','577d141e24597739c5255e01']
SCOPE=['57ac965c24597706be5f975c','59db7e1086f77448be30ddf3','5c0517910db83400232ffee5','5c1cdd512e22161b267d91ae','544a3a774bdc2d3a388b4567','618a75f0bd321d49084cd399','5cf638cbd7f00c06595bc936','5c82342f2e221644f31c060e','5b3f7c1c5acfc40dc5296b1d','5b2388675acfc4771e1be0be']
for i in RED+SCOPE: assert i in items,i
assert all(parent(i) in SHORT for i in RED) and all(parent(i) in MEDIUM|{'55818add4bdc2d5b648b456f'} for i in SCOPE)
# Mounts that hold a sight on top, the plain ones first.
mounts=[i for i,x in items.items() if x['_parent']==MOUNT and any('scope' in s for s in slots(i))]
mounts.sort(key=lambda i:(len(slots(i)),items[i]['_props'].get('Weight',1),i))
class Part:
    def __init__(s,tpl,path): s.tpl,s.path=tpl,path
def build(pre):
    raw=presets[pre]['_items']; byid={x['_id']:x for x in raw}; parts=[]
    def path(x): return '' if x is raw[0] else (path(byid[x['parentId']])+'/'+x['slotId']).strip('/')
    return [Part(x['_tpl'],path(x)) for x in raw if x['_tpl'] in items]
def kids(parts,p): return [q for q in parts if q is not p and q.path.rpartition('/')[0]==p.path and q.path]
def stripped(parts):
    """Without the sights that are on it, and the mounts that held nothing else."""
    gone=[p for p in parts if parent(p.tpl) in SHORT|MEDIUM|{SPECIAL}]
    while True:
        more=[p for p in parts if p not in gone and parent(p.tpl)==MOUNT and kids(parts,p) and all(k in gone for k in kids(parts,p))]
        if not more: break
        gone+=more
    left=[p for p in parts if not any(p is g or p.path.startswith(g.path+'/') for g in gone)]
    tops=[g.path for g in gone if not any(g.path.startswith(o.path+'/') for o in gone if o is not g)]
    return left,tops
def free(parts):
    used={p.path for p in parts}; out=[]
    for p in parts:
        for s in slots(p.tpl):
            path=(p.path+'/'+s).strip('/')
            if path not in used and ('scope' in s or 'mount' in s): out.append((p.tpl,s,path))
    # On top of the receiver, and not out on the handguard.
    return sorted(out,key=lambda o:('handguard' in o[2] or 'barrel' in o[2] or 'gas' in o[2] or 'foregrip' in o[2],'scope' not in o[1],o[2].count('/'),o[2]))
def peaceful(parts,new):
    have=[p.tpl for p in parts]; bad=set().union(*[conflicts(t) for t in have])
    return all(n not in bad and not conflicts(n)&set(have+new) for n in new)
def chains(parts,sight):
    for tpl,slot,path in free(parts):
        if sight in takes(tpl,slot): yield path,[sight]
    for tpl,slot,path in free(parts):
        ok=takes(tpl,slot)
        for m in mounts:
            if m in ok:
                for s in slots(m):
                    if 'scope' in s and sight in takes(m,s): yield path,[m,sight]
    for tpl,slot,path in free(parts):
        ok=takes(tpl,slot)
        for m in mounts:
            if m in ok:
                for s in slots(m):
                    if 'scope' in s:
                        for n in mounts:
                            if n!=m and n in takes(m,s) and any('scope' in t and sight in takes(n,t) for t in slots(n)): yield path,[m,n,sight]
def place(parts,sight):
    return next((c for c in chains(parts,sight) if peaceful(parts,c[1]) and not('handguard' in c[0] or 'barrel' in c[0] or 'foregrip' in c[0] or 'gas' in c[0])),None)
def nice(z): return ' / '.join(f'{v:g}x' for v in (z if len(z)<3 else [z[0],z[-1]]))
rows=[];count={}
assert all(i in items and parent(i)==IRON for i in TALL)
assert CROWDED<={pre for _,_,_,pre,_ in guns}
for step,gname,tpl,pre,pistol in guns:
    parts=build(pre); own=[p for p in parts if parent(p.tpl) in SHORT|MEDIUM|{SPECIAL}]
    left,gone=stripped(parts); options=[]
    special=[p for p in own if parent(p.tpl)==SPECIAL]; optic=[p for p in own if parent(p.tpl) in MEDIUM]
    keep=(special or optic or own or [None])[0]
    if keep: options.append(('Own',parent(keep.tpl) in SHORT,keep.tpl,'',[],''))
    tall=[p.path for p in left if p.tpl in TALL]; gone=gone+tall; left=[p for p in left if not any(p.path==t or p.path.startswith(t+'/') for t in tall)]
    def add(found,short,most):
        for s in found:
            if sum(o[1]==short for o in options)>=most: break
            if name(s) in [name(o[2]) for o in options]: continue
            c=place(left,s)
            box=[p.path for p in left if short and pre in CROWDED and p.tpl in LASERS]
            if c: options.append(('New',short,s,c[0],c[1],';'.join(gone+box)))
    add(RED,True,2)
    if pistol=='false': add(SCOPE,False,2)
    options.sort(key=lambda o:not o[1])
    iron=any(parent(p.tpl)==IRON for p in parts) or pistol=='true'
    count.setdefault(len(options),[]).append(gname)
    print(step,gname,'| iron' if iron else '| NO IRON','|',' ; '.join(f"{'S' if o[1] else 'M'} {name(o[2])} {nice(zoom(o[2]))} @{o[3]} via {[name(x) for x in o[4][:-1]]}" + (' OWN' if o[0]=='Own' else '') for o in options))
    for o in options:
        q=', '.join(f'"{x}"' for x in o[4])
        rows.append(f'        new("{pre}", {"true" if o[1] else "false"}, "{o[2]}", "{nice(zoom(o[2]))}", "{o[5]}", "{o[3]}"{", " if q else ""}{q})')
for k in sorted(count): print(k,len(count[k]),count[k] if k<3 else '')
open(os.path.join(HERE,'SightList.cs'),'w',encoding='utf-8',newline='\n').write('''namespace LastShift;

/// <param name="Preset">The build it is for.</param>
/// <param name="Short">For short range, or else for medium range.</param>
/// <param name="Zoom">For the card.</param>
/// <param name="Remove">The places of what has to come off first, with a semicolon between them.</param>
/// <param name="Place">Where it goes, as the names of the slots from the gun on.</param>
/// <param name="Parts">What goes there, each on the one before it. Nothing if the build has this sight already.</param>
internal sealed record SightOption(string Preset, bool Short, string Sight, string Zoom, string Remove, string Place, params string[] Parts);

/// <summary>Made from the game's data by tools/make_sight_list.py, which checks that everything fits.</summary>
internal static class SightList
{
    public static readonly SightOption[] All =
    {
'''+',\n'.join(rows)+'''
    };
}
''')
