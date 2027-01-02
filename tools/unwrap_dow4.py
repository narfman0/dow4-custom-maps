#!/usr/bin/env python3
"""Dawn of War IV: the game's exe without Valve's wrapper, so a test sandbox starts without Steam.

The shipped DawnOfWar4.exe is wrapped in Steam's DRM: its code section is encrypted and a stub starts in its
place, which only lets a process through that Steam itself launched (a start by hand asks Steam to relaunch
the game and quits). While the game runs, the code section is decrypted in memory. This tool copies it from a
running game (the process is only read through /proc, nothing is written to it), and writes an exe that starts
on its own: the same file with the code section from memory, the entry point set to the program's own start
and the wrapper's section zeroed. Nothing else in the game changes. Started that way the game finds no Steam
API, sets its own "not initialized" flag and plays.

  unwrap_dow4.py dump                wait for a running DoW4Test.exe (any sandbox run Steam starts), copy its
                                     image to ~/.cache/dow4-unwrap/<exe sha256>/image.bin (one per game build)
  unwrap_dow4.py build <out exe>     write the unwrapped exe of the installed game build into <out exe>
  unwrap_dow4.py check <exe>         exit 0 when <exe> is the unwrapped exe of the installed build

The shipped exe is looked for in env DOW4_GAME_EXE (boxrun.sh names the one its sandbox was made from), then in
~/dow4-test/game, then in the Steam folder.

boxrun.sh with DIRECT=1 in the environment uses it (sandbox exe swapped for the run, put back afterwards).
The unwrapped exe is a modified copy of the game's own program: it stays on the test machine, goes into no
repository, zip or release. After a game update the dump has to be made once more (the code changes with
every build): one ordinary Steam-started run with `dump` waiting beside it.
"""
import hashlib, os, re, struct, subprocess, sys, time

EXE = 'DoW4Test.exe'                                   # the sandbox's name for the game exe (sandbox.sh)
_PLACES = [os.path.expanduser(p + '/DawnOfWar4/DawnOfWar4.exe') for p in ('~/dow4-test/game', '~/.local/share/Steam/steamapps/common/DawnOfWar4')]
GAME_EXE = os.environ.get('DOW4_GAME_EXE') or next((p for p in _PLACES if os.path.exists(p)), _PLACES[0])
CACHE = os.path.expanduser('~/.cache/dow4-unwrap')
# The program's own entry point, found and verified by runs that reached the game without Steam. Per game build
# (first 16 hex digits of the shipped exe's sha256). Other values tried for build 27447005: 0x1f5c hangs at start.
ENTRY = {'90a1aae2a57bed4c': 0x1264}


def sha16(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for block in iter(lambda: f.read(1 << 20), b''):
            h.update(block)
    return h.hexdigest()[:16]


def sections(d):
    pe = struct.unpack_from('<I', d, 0x3c)[0]
    nsec, = struct.unpack_from('<H', d, pe + 6)
    opt = pe + 24
    out = []
    for i in range(nsec):
        s = opt + struct.unpack_from('<H', d, pe + 20)[0] + i * 40
        nm = bytes(d[s:s+8]).rstrip(b'\0').decode()
        out.append((nm,) + struct.unpack_from('<IIII', d, s + 8))
    return opt, out


def dump(timeout=1800, after=3.0):
    t0 = time.time()
    pid = None
    while time.time() - t0 < timeout:
        for p in os.listdir('/proc'):
            if not p.isdigit():
                continue
            try:
                cmd = open(f'/proc/{p}/cmdline', 'rb').read().split(b'\0')[0].decode(errors='replace')
            except OSError:
                continue
            if cmd.lower().endswith(EXE.lower()) and re.match(r'^[A-Z]:', cmd):
                pid = int(p)
                break
        if pid:
            break
        time.sleep(0.25)
    if not pid:
        sys.exit(f'no running {EXE} within {timeout} s: start a sandbox run through Steam first')
    time.sleep(after)
    base = None
    for line in open(f'/proc/{pid}/maps'):
        parts = line.split()
        if len(parts) > 5 and parts[5].endswith('/' + EXE):
            lo = int(parts[0].split('-')[0], 16)
            base = lo if base is None else min(base, lo)
    if base is None:
        sys.exit(f'process {pid} has no mapping of {EXE}')
    mem = open(f'/proc/{pid}/mem', 'rb', buffering=0)
    mem.seek(base)
    hdr = mem.read(0x1000)
    opt, secs = sections(hdr)
    size_img, = struct.unpack_from('<I', hdr, opt + 56)
    image_base, = struct.unpack_from('<Q', hdr, opt + 24)
    if image_base != base:
        sys.exit(f'image loaded at {base:#x}, not at its preferred {image_base:#x}: the code would hold wrong addresses')
    buf = bytearray(size_img)
    buf[0:0x1000] = hdr
    short = []
    for nm, vsz, va, rsz, rptr in secs:
        got = 0
        for off in range(0, vsz, 0x1000):
            n = min(0x1000, vsz - off)
            try:
                mem.seek(base + va + off)
                data = mem.read(n)
            except OSError:
                data = b''
            if len(data) == n:
                buf[va + off:va + off + n] = data
                got += n
        print(f'  {nm:8s} {got:#x} of {vsz:#x} bytes read')
        if got < vsz and nm == '.text':
            short.append(nm)
    if short:
        sys.exit(f'could not read the whole code section of pid {pid}')
    # which game build this is: the exe's header and all sections but the code are the shipped ones
    key = None
    if os.path.exists(GAME_EXE):
        d = open(GAME_EXE, 'rb').read()
        _, gsecs = sections(d)
        same = all(bytes(buf[va:va + min(vsz, rsz)]) == d[rptr:rptr + min(vsz, rsz)] for nm, vsz, va, rsz, rptr in gsecs if nm in ('.pdata', '.rsrc', '.reloc'))
        if same:
            key = sha16(GAME_EXE)
    out = f'{CACHE}/{key or "unknown"}'
    os.makedirs(out, exist_ok=True)
    open(f'{out}/image.bin', 'wb').write(buf)
    open(f'{out}/source.txt', 'w').write(f'{GAME_EXE} sha256 {key}\n' if key else 'game exe not identified\n')
    print(f'wrote {out}/image.bin (pid {pid}, game build {key or "not identified"})')


def build(out):
    key = sha16(GAME_EXE)
    image = f'{CACHE}/{key}/image.bin'
    if not os.path.exists(image):
        sys.exit(f'no dump of game build {key}: run a sandbox match through Steam with `dump` waiting beside it')
    if key not in ENTRY:
        sys.exit(f'the entry point of game build {key} is not known yet (see ENTRY in this file)')
    d = bytearray(open(GAME_EXE, 'rb').read())
    mem = open(image, 'rb').read()
    opt, secs = sections(d)
    for nm, vsz, va, rsz, rptr in secs:
        if nm == '.text':
            d[rptr:rptr + rsz] = mem[va:va + rsz]
        if nm == '.bind':
            d[rptr:rptr + rsz] = b'\0' * rsz
    struct.pack_into('<I', d, opt + 16, ENTRY[key])      # AddressOfEntryPoint
    struct.pack_into('<I', d, opt + 64, 0)               # CheckSum
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    open(out, 'wb').write(d)
    print(f'{out}: unwrapped exe of game build {key}, entry {ENTRY[key]:#x}')


def check(path):
    key = sha16(GAME_EXE)
    tmp = f'{CACHE}/{key}/check.exe'
    try:
        build(tmp)
    except SystemExit:
        return 1
    ok = sha16(tmp) == sha16(path)
    os.unlink(tmp)
    print(f'{path} is {"the" if ok else "NOT the"} unwrapped exe of game build {key}')
    return 0 if ok else 1


if __name__ == '__main__':
    cmd, args = sys.argv[1], sys.argv[2:]
    if cmd == 'dump':
        dump()
    elif cmd == 'build':
        build(*args)
    elif cmd == 'check':
        sys.exit(check(*args))
    else:
        sys.exit(__doc__)
