#!/usr/bin/env python3
"""Gets the window animations of MateEngine's Steam version out of your own copy of it, for your own build of this fork.

    python3 Tools/steam-clips.py [folder of the game]

Reads <Steam library>/steamapps/common/MateEngine (found through Steam's libraryfolders.vdf; nothing is written there) and
writes .anim files to Assets/Private/Resources/PrivateClips, which git ignores. Build the player afterwards.

The animations belong to MateEngine's author, who doesn't allow publishing them: don't commit or share them, or a build
made with them.

How it works: the game's files name the animated values only by number. PET_WINDOW_PEEK is in both the Steam version and
the public code, so comparing its curves tells which number is which.
"""
import glob, math, os, re, struct, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PEEK = ROOT + '/Assets/MATE ENGINE - Animations/PET_HIDING/PET_WINDOW_PEEK.anim'
OUT = ROOT + '/Assets/Private/Resources/PrivateClips'
ASSETS = 'MateEngineX_Data/sharedassets0.assets'
CLIPS = ['PET_WINDOW_LEAN', 'PET_WINDOW_STUMBLE', 'PET_WINDOW_HOP', 'PET_WINDOW_JUMP', 'PET_WINDOW_LAND', 'PET_WINDOW_FALL',
         'PET_WINDOW_BRACE', 'PET_WINDOW_RECOVER', 'PET_FLOOR_LAND', 'PET_SCREEN_REACH', 'PET_SCREEN_HANG']

def find_game():
    home = os.path.expanduser('~')
    for root in ('.local/share/Steam', '.steam/steam', '.steam/root', '.var/app/com.valvesoftware.Steam/.local/share/Steam',
                 'snap/steam/common/.local/share/Steam'):
        for vdf in glob.glob(f'{home}/{root}/steamapps/libraryfolders.vdf'):
            for lib in re.findall(r'"path"\s+"([^"]+)"', open(vdf, errors='replace').read()) + [f'{home}/{root}']:
                if os.path.exists(f'{lib}/steamapps/common/MateEngine/{ASSETS}'): return f'{lib}/steamapps/common/MateEngine'

class Rd:
    def __init__(s,b,p=0,e='<'): s.b=b;s.p=p;s.e=e
    def u(s,f): v=struct.unpack_from(s.e+f,s.b,s.p); s.p+=struct.calcsize(s.e+f); return v[0]
    def z(s): e=s.b.index(0,s.p); v=s.b[s.p:e]; s.p=e+1; return v.decode()
    def al(s,n=4): s.p=(s.p+n-1)//n*n
    def s(s): n=s.u('i'); assert 0<=n<100000; v=bytes(s.b[s.p:s.p+n]); s.p+=n; s.al(); return v.decode('utf8','replace')
def objs(path):
    b=open(path,'rb').read(); r=Rd(b,16,'>'); en=b[16]; r.p=20; r.u('I'); r.u('q'); off=r.u('q'); r.u('q')
    r.e='>' if en else '<'; uv=r.z(); r.u('i'); tt=r.u('B'); types=[]
    for _ in range(r.u('i')):
        c=r.u('i'); r.u('B'); r.u('h')
        if c==114: r.p+=16
        r.p+=16; types.append(c)
    o=[]
    for _ in range(r.u('i')):
        r.al(); pid=r.u('q'); st=r.u('q'); sz=r.u('I'); t=r.u('I'); o.append((types[t],pid,off+st,sz))
    return b,o

def clip(b,p,sz):
    r=Rd(b,p); f=lambda n:[r.u('f') for _ in range(n)]; arr=lambda c:[r.u(c) for _ in range(r.u('i'))]
    c={'name':r.s()}; c['flags']=[r.u('B') for _ in range(3)]; r.al()
    ns=[r.u('i') for _ in range(7)]; assert ns==[0]*7,(c['name'],ns)
    c['rate']=r.u('f'); r.u('i'); f(6); c['msize']=r.u('I')
    X=lambda:f(10)
    def hand(): X(); arr('f'); f(4)
    X(); f(3); f(4)
    for _ in range(r.u('i')): X(); f(2); f(3); f(1)
    hand(); hand(); arr('f'); [f(3) for _ in range(r.u('i'))]
    c['startX'],c['stopX'],_,_=X(),X(),X(),X(); c['avg']=f(3)
    n=r.u('i'); sd=b[r.p:r.p+4*n]; r.p+=4*n; sc=r.u('H'); dcc=r.u('H')
    df,dn=r.u('i'),r.u('I'); dr,db=f(2); ds=arr('f'); cc=arr('f')
    c['start'],c['stop'],c['orient'],c['level'],c['cycle'],c['ang']=f(6)
    c['index']=arr('i'); c['delta']=[f(2) for _ in range(r.u('i'))]; c['refpose']=arr('f')
    c['bools']=[r.u('B') for _ in range(11)]; r.al()
    B=[]
    for _ in range(r.u('i')):
        path,at=r.u('I'),r.u('I'); r.u('i'); r.u('q'); ty=r.u('i'); fl=[r.u('B') for _ in range(4)]; B.append((path,at,ty,fl))
    c['bind']=B; c['counts']=(sc,dcc,dn,len(cc),df); c['left']=p+sz-r.p
    # streamed frames: time, n, (index, a,b,c,d)
    q=Rd(sd); cur={i:[] for i in range(sc)}
    while q.p<len(sd):
        t=q.u('f'); 
        for _ in range(q.u('i')):
            i=q.u('i'); a=[q.u('f') for _ in range(4)]; cur[i].append((t,a))
    c['S'],c['D'],c['C'],c['dr'],c['db']=cur,ds,cc,dr,db
    def value(i,t):
        if i<sc:
            k=None
            for tt,a in cur[i]:
                if tt<=t: k=(tt,a)
                else: break
            if k is None: return None
            if math.isinf(k[0]) or k[0]<-1e30: return k[1][3]
            x=t-k[0]; a=k[1]; return ((a[0]*x+a[1])*x+a[2])*x+a[3]
        j=i-sc
        if j<dn:
            x=max(0,min(df-1,(t-db)*dr)); m=int(x); n=min(df-1,m+1); u=x-m; return ds[m*dn+j]*(1-u)+ds[n*dn+j]*u
        return cc[j-dn]
    c['value']=value
    return c
def clips(path):
    b,o=objs(path); return {k['name']:k for k in (clip(b,p,sz) for t,pid,p,sz in o if t==74 and not Rd(b,p).s().startswith('ME Slot'))}

def source(path):
    """name -> keys (time, value, in, out) of an .anim's float curves"""
    t = open(path).read(); t = t[t.index('m_FloatCurves:'):t.index('m_PPtrCurves:')]; out = {}
    for blk in t.split('  - serializedVersion: 2\n    curve:')[1:]:
        out[re.search(r'\n    attribute: (.*)', blk)[1]] = [tuple(map(float, k)) for k in
            re.findall(r'time: (\S+)\n\s+value: (\S+)\n\s+inSlope: (\S+)\n\s+outSlope: (\S+)', blk)]
    return out

def ev(ks, t):
    if t <= ks[0][0]: return ks[0][1]
    for a, b in zip(ks, ks[1:]):
        if t <= b[0]:
            h = b[0]-a[0]; u = (t-a[0])/h
            if math.isinf(a[3]) or math.isinf(b[2]): return a[1]
            return (2*u**3-3*u*u+1)*a[1]+(u**3-2*u*u+u)*h*a[3]+(-2*u**3+3*u*u)*b[1]+(u**3-u*u)*h*b[2]
    return ks[-1][1]

def names(all_clips):
    """attribute id -> curve name: the source curve with the same values. Curves that are the same: in file order."""
    k, s = all_clips['PET_WINDOW_PEEK'], source(PEEK)
    T = [k['start']+(k['stop']-k['start'])*i/23 for i in range(24)]
    V = {a: [ev(c, t) for t in T] for a, c in s.items()}
    ids = sorted((b[1], i) for i, b in enumerate(k['bind'])); free = list(V); got = {}
    # the ids go up in the order of the file's binding table, which is the order of its curves
    order = [int(x) for x in re.findall(r'      attribute: (\d+)\n', open(PEEK).read())]
    for a, i in ids:
        v = [k['value'](i, t) for t in T]
        same = [n for n in free if max(abs(p-q) for p, q in zip(v, V[n])) < 0.004]
        assert same, a
        first = min(same, key=lambda n: (round(max(abs(p-q) for p, q in zip(v, V[n])), 4), free.index(n)))
        got[a] = (first, len(same)); free.remove(first)
    assert not free
    return {a: n for a, (n, _) in got.items()}, {a: c for a, (_, c) in got.items() if c > 1}, order

def keys(k, i):
    """the curve of binding i as Hermite keys"""
    sc, dc, dn = k['counts'][0], k['counts'][1], k['counts'][2]
    assert dc == 0 and dn == 0, 'dense curves: not done'
    if i >= sc: v = k['C'][i-sc]; return [(k['start'], v, 0., 0.), (k['stop'], v, 0., 0.)]
    out = []; prev = None
    for t, (a, b, c, d) in k['S'][i]:
        if t < -1e30 or math.isinf(t): prev = None; first = d; continue
        ins = c if prev is None else (3*prev[1][0]*(t-prev[0])+2*prev[1][1])*(t-prev[0])+prev[1][2]
        out.append((t, d, ins, c)); prev = (t, (a, b, c, d))
    if not out: out = [(k['start'], first, 0., 0.)]
    return out

def write(k, name, table):
    head = open(PEEK).read(); lines = []
    for i, b in enumerate(k['bind']):
        lines.append('  - serializedVersion: 2\n    curve:\n      serializedVersion: 2\n      m_Curve:\n')
        for t, v, a, c in keys(k, i):
            lines.append(f'      - serializedVersion: 3\n        time: {t:.9g}\n        value: {v:.9g}\n        inSlope: {a:.9g}\n        outSlope: {c:.9g}\n'
                         '        tangentMode: 0\n        weightedMode: 0\n        inWeight: 0.33333334\n        outWeight: 0.33333334\n')
        lines.append(f'      m_PreInfinity: 2\n      m_PostInfinity: 2\n      m_RotationOrder: 4\n    attribute: {table[b[1]]}\n    path: \n    classID: 95\n    script: {{fileID: 0}}\n    flags: 16\n')
    curves = ''.join(lines); g = lambda x: f'{x:.9g}'; B = k['bools']
    settings = ('  m_AnimationClipSettings:\n    serializedVersion: 2\n    m_AdditiveReferencePoseClip: {fileID: 0}\n    m_AdditiveReferencePoseTime: 0\n'
        f"    m_StartTime: {g(k['start'])}\n    m_StopTime: {g(k['stop'])}\n    m_OrientationOffsetY: {g(k['orient'])}\n    m_Level: {g(k['level'])}\n    m_CycleOffset: {g(k['cycle'])}\n"
        f'    m_HasAdditiveReferencePose: 0\n    m_LoopTime: {B[1]}\n    m_LoopBlend: {B[2]}\n    m_LoopBlendOrientation: {B[3]}\n    m_LoopBlendPositionY: {B[4]}\n    m_LoopBlendPositionXZ: {B[5]}\n'
        f'    m_KeepOriginalOrientation: {B[7]}\n    m_KeepOriginalPositionY: {B[8]}\n    m_KeepOriginalPositionXZ: {B[9]}\n    m_HeightFromFeet: {B[10]}\n    m_Mirror: {B[0]}\n')
    t = head[:head.index('  m_FloatCurves:')].replace('m_Name: PET_WINDOW_PEEK', 'm_Name: '+name) + '  m_FloatCurves:\n' + curves
    t += re.sub(r'm_SampleRate: .*', f"m_SampleRate: {g(k['rate'])}", head[head.index('  m_PPtrCurves:'):head.index('  m_ClipBindingConstant:')])
    t += '  m_ClipBindingConstant:\n    genericBindings: []\n    pptrCurveMapping: []\n' + settings
    t += '  m_EditorCurves:\n' + curves + head[head.index('  m_EulerEditorCurves:'):]
    path = f'{OUT}/{name}.anim'; open(path, 'w').write(t)
    s = source(path); T = [k['start']+(k['stop']-k['start'])*i/97 for i in range(98)]
    worst = max(abs(ev(s[table[b[1]]], t)-k['value'](i, t)) for i, b in enumerate(k['bind']) for t in T)
    print(f"{name}: {k['stop']-k['start']:.2f} s, {len(s)} curves, loops {B[1]}, worst difference to the Steam clip {worst:.6f}")

def main():
    game = sys.argv[1] if len(sys.argv) > 1 else find_game()
    if not game or not os.path.exists(f'{game}/{ASSETS}'):
        sys.exit("MateEngine's Steam version was not found: install it in Steam, or give its folder as the argument.")
    try: found = clips(f'{game}/{ASSETS}'); table, _, _ = names(found)
    except (AssertionError, struct.error, ValueError, KeyError, IndexError) as e:
        sys.exit(f"Can't read this version of the game: its files have changed since this script was written ({e!r}).")
    os.makedirs(OUT, exist_ok=True)
    missing = [n for n in CLIPS if n not in found]
    for n in CLIPS:
        if n in found: write(found[n], n, table)
    if missing: sys.exit('Not in this version of the game: ' + ', '.join(missing))
    print(f'Written to {OUT}. They are for your own builds only: do not share them.')

if __name__ == '__main__':
    main()
