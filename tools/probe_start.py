import os,time,sys,glob
# probe_start.py <sandbox dir> <out file>: timestamps every log line of a start, plus the busiest threads and file
# reads once a second, to see where a slow start spends its time.
BOX=sys.argv[1]; G=BOX+'/game/DawnOfWar4/BepInEx/'
PL=BOX+'/prefix/pfx/drive_c/users/steamuser/AppData/LocalLow/KingArt GmbH/DawnOfWar4/Player.log'
def pid():
    for p in glob.glob('/proc/[0-9]*'):
        try:
            c=open(p+'/cmdline').read()
            if 'DoW4Test.exe' in c and '\\'+os.path.basename(BOX)+'\\' in c and c[1:2]==':' and 'steam.exe' not in c.split(chr(0))[0]: return p[6:]
        except OSError: pass
old=pid(); out=open(sys.argv[2],'w',buffering=1)
def w(*a): print(f'{time.time():.2f}',*a,file=out)
end=time.time()+3000
while time.time()<end:
    p=pid()
    if p and p!=old: break
    time.sleep(.2)
else: sys.exit()
w('START',p); t0=time.time(); pos={}; prev={}; hz=os.sysconf('SC_CLK_TCK'); last=0
while time.time()-t0<260 and os.path.exists('/proc/'+p):
    for n,f in(('P',PL),('B',G+'LogOutput.log'),('A',G+'autoplay/autoplay.log')):
        try:
            s=os.path.getsize(f)
            if n not in pos: pos[n]=0 if os.path.getmtime(f)>t0-3 else None
            if pos[n] is None:
                if os.path.getmtime(f)>t0-3: pos[n]=0
                else: del pos[n]; continue
            if s<pos[n]: pos[n]=0
            if s>pos[n]:
                with open(f,'rb') as h: h.seek(pos[n]); d=h.read()
                pos[n]+=len(d)
                for l in d.decode('utf8','replace').splitlines():
                    if l.strip(): w(n,l[:230])
        except OSError: pass
    if time.time()-last>=1:
        dt=time.time()-last; last=time.time(); r=[]
        for t in glob.glob(f'/proc/{p}/task/*'):
            try:
                s=open(t+'/stat').read(); nm=s[s.index('(')+1:s.rindex(')')]; q=s[s.rindex(')')+2:].split(); c=int(q[11])+int(q[12])
                k=t.split('/')[-1]; u=(c-prev.get(k,c))/hz/dt; prev[k]=c
                if u>.15: r.append((round(u,2),nm,k))
            except (OSError,ValueError): pass
        try:
            io=dict(x.split(': ') for x in open(f'/proc/{p}/io').read().splitlines())
            w('T',sorted(r,reverse=True)[:7],'sum',round(sum(x[0] for x in r),1),'rchar',int(io['rchar'])//2**20,'disk',int(io['read_bytes'])//2**20)
        except OSError: pass
    time.sleep(.1)
w('END')
