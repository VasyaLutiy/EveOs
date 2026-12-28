"""Signals to the pilot (#133) with the real Codex and a model played here.

    powershell -ExecutionPolicy Bypass -File arcs\\architecture-2\\Test-Wake.ps1 -Build
    python tests\\wake_window.py <folder of an observer recording> <from> <to>

The recording must show the end of a warp with enemies between the two frames.
The launcher runs with a stand-in instead of Codex and only gives its arguments.
Then the real Codex runs with them in a console of this script, with its own home,
a local model and the tools of the pilot on the virtual client. No game, no
desktop input, no account, no network. About four minutes.
"""
import ctypes, glob, http.server, json, os, re, shutil, stat, subprocess, sys, tempfile, threading, time
from ctypes import wintypes as w

root = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
codex = os.environ['LOCALAPPDATA'] + r'\Programs\OpenAI\Codex\bin\codex.exe'
bench = root + r'\bin\WakeTests.exe'
sys.stdout.reconfigure(encoding='utf-8')


# A console of our own. Closing it is what the cross of a window does.
k = ctypes.WinDLL('kernel32', use_last_error=True)


class Coord(ctypes.Structure):
    _fields_ = [('X', ctypes.c_short), ('Y', ctypes.c_short)]


class Startup(ctypes.Structure):
    _fields_ = [('cb', w.DWORD), ('a', ctypes.c_void_p * 3)] + [('n%d' % i, w.DWORD) for i in range(8)] + \
               [('b', w.WORD * 2), ('c', ctypes.c_void_p), ('std', w.HANDLE * 3), ('list', ctypes.c_void_p)]


class Info(ctypes.Structure):
    _fields_ = [('process', w.HANDLE), ('thread', w.HANDLE), ('pid', w.DWORD), ('tid', w.DWORD)]


class Entry(ctypes.Structure):
    _fields_ = [('size', w.DWORD), ('usage', w.DWORD), ('pid', w.DWORD), ('heap', ctypes.c_size_t), ('module', w.DWORD),
                ('threads', w.DWORD), ('parent', w.DWORD), ('prio', ctypes.c_long), ('flags', w.DWORD), ('name', ctypes.c_wchar * 260)]


k.CreatePseudoConsole.argtypes = [Coord, w.HANDLE, w.HANDLE, w.DWORD, ctypes.POINTER(ctypes.c_void_p)]
k.ClosePseudoConsole.argtypes = [ctypes.c_void_p]
k.UpdateProcThreadAttribute.argtypes = [ctypes.c_void_p, w.DWORD, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_void_p]
k.InitializeProcThreadAttributeList.argtypes = [ctypes.c_void_p, w.DWORD, w.DWORD, ctypes.POINTER(ctypes.c_size_t)]
k.WaitForSingleObject.argtypes = [w.HANDLE, w.DWORD]
k.TerminateProcess.argtypes = [w.HANDLE, w.UINT]
k.CreateToolhelp32Snapshot.restype = w.HANDLE
k.Process32FirstW.argtypes = k.Process32NextW.argtypes = [w.HANDLE, ctypes.POINTER(Entry)]
k.CloseHandle.argtypes = [w.HANDLE]


class Console:
    def __init__(self, args, env, cwd):
        def pipe():
            r, x = w.HANDLE(), w.HANDLE()
            assert k.CreatePipe(ctypes.byref(r), ctypes.byref(x), None, 0)
            return r, x
        here, self.keys = pipe()
        self.out, there = pipe()
        self.console = ctypes.c_void_p()
        assert k.CreatePseudoConsole(Coord(160, 50), here, there, 0, ctypes.byref(self.console)) == 0
        size = ctypes.c_size_t()
        k.InitializeProcThreadAttributeList(None, 1, 0, ctypes.byref(size))
        self.attributes = ctypes.create_string_buffer(size.value)
        assert k.InitializeProcThreadAttributeList(self.attributes, 1, 0, ctypes.byref(size))
        assert k.UpdateProcThreadAttribute(self.attributes, 0, 0x20016, self.console, ctypes.sizeof(ctypes.c_void_p), None, None)
        start, info = Startup(), Info()
        start.cb = ctypes.sizeof(Startup)
        start.n7 = 0x100
        start.list = ctypes.cast(self.attributes, ctypes.c_void_p).value
        block = ctypes.create_unicode_buffer('\0'.join('%s=%s' % x for x in sorted(env.items(), key=lambda x: x[0].upper())) + '\0\0')
        line = ctypes.create_unicode_buffer(subprocess.list2cmdline(args))
        if not k.CreateProcessW(None, line, None, None, False, 0x80400, block, cwd, ctypes.byref(start), ctypes.byref(info)):
            raise ctypes.WinError(ctypes.get_last_error())
        k.CloseHandle(here)
        k.CloseHandle(there)
        self.process, self.pid, self.raw, self.open, self.allowed = info.process, info.pid, b'', True, set()
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        b, n = ctypes.create_string_buffer(65536), w.DWORD()
        while k.ReadFile(self.out, b, 65536, ctypes.byref(n), None) and n.value:
            self.raw += b.raw[:n.value]
            if b'\x1b[6n' in b.raw[:n.value]:
                self.write('\x1b[1;1R')
            if b'\x1b[c' in b.raw[:n.value]:
                self.write('\x1b[?62c')

    def write(self, text):
        d, n = text.encode(), w.DWORD()
        k.WriteFile(self.keys, d, len(d), ctypes.byref(n), None)

    def say(self, text):
        self.write(text)
        time.sleep(.7)
        self.write('\r')

    def ended(self, seconds=0):
        return k.WaitForSingleObject(self.process, int(seconds * 1000)) == 0

    def cross(self):
        if self.open:
            self.open = False
            k.ClosePseudoConsole(self.console)

    def text(self):
        return re.sub(r'\x1b(\[[0-9;?<>=]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\))', ' ', self.raw.decode('utf-8', 'replace'))


def family(pid):
    """This process and all below it, by name only."""
    snap, e, all_ = k.CreateToolhelp32Snapshot(2, 0), Entry(), []
    e.size = ctypes.sizeof(Entry)
    more = k.Process32FirstW(snap, ctypes.byref(e))
    while more:
        all_.append((e.pid, e.parent, e.name))
        more = k.Process32NextW(snap, ctypes.byref(e))
    k.CloseHandle(snap)
    found = [x for x in all_ if x[0] == pid]
    for one in found:
        found += [x for x in all_ if x[1] == one[0] and x not in found]
    return found


# The model. It answers by the last words of the thread.
GESTURE = '''const m=tools, J=r=>JSON.parse(r.content[0].text);
const s=J(await m.mcp__eveos_mouse__get_window({})).sessionId;
for(let i=0;i<3;i++){
 const f=J(await m.mcp__eveos_mouse__screenshot({})).frameId;
 const r=J(await m.mcp__eveos_mouse__press_key({sessionId:s,sourceFrameId:f,operationId:"g"+i,key:"Up",holdMs:3000,waitAfterMs:0}));
 text("GESTURE "+i+" completed="+r.holdCompleted+" released="+r.releaseSucceeded+" held="+r.heldMs+" status="+r.status+" "+(r.reason||""));
}'''

# Is the fight by a blueprint open? The name of a blueprint that does not exist
# keeps the simulated ship where it is.
FIGHT = '''const f=async a=>JSON.parse((await tools.mcp__eveos_mouse__combat_blueprint(a)).content[0].text);
const l=await f({op:"list"}), s=await f({op:"start",requestId:"r1",blueprint:"none",durationSec:15});
text("FIGHT input="+l.input+" start="+s.reason+" END");'''

SCRIPTS = {'HELLO': 'text("TOOLS "+ALL_TOOLS.map(t=>t.name).sort().join(" ")+" END")', 'FLY': GESTURE, 'FIGHT': FIGHT,
           'BIND': 'text((await tools.mcp__eveos_mouse__get_window({})).content[0].text.slice(0,40))'}


class Model:
    def __init__(self):
        self.asked, self.count, me = [], 0, self

        class Handler(http.server.BaseHTTPRequestHandler):
            protocol_version = 'HTTP/1.1'

            def log_message(self, *a):
                pass

            def do_GET(self):
                self.send_error(404)

            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers.get('content-length', 0))) or b'{}')
                if not self.path.endswith('/responses'):
                    return self.send_error(404)
                me.asked.append((time.time(), body))
                item = me.answer(body)
                self.send_response(200)
                self.send_header('Content-Type', 'text/event-stream')
                self.send_header('Connection', 'close')
                self.end_headers()
                r = {'id': 'resp_%d' % len(me.asked), 'object': 'response', 'model': body.get('model'), 'status': 'in_progress', 'output': []}
                for kind, rest in (('response.created', {'response': r}), ('response.output_item.done', {'output_index': 0, 'item': item}),
                                   ('response.completed', {'response': dict(r, status='completed', output=[item])})):
                    self.wfile.write(('event: %s\ndata: %s\n\n' % (kind, json.dumps(dict(type=kind, **rest)))).encode())
                    self.wfile.flush()
        self.server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        self.port = self.server.server_address[1]
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def answer(self, body):
        self.count += 1
        # Codex may add a note of its own after the words of a person.
        last = ([x for x in body.get('input') or [] if x.get('type') != 'configuration_update'] or [{}])[-1]
        said = json.dumps(last.get('content'), ensure_ascii=False) if last.get('role') == 'user' else ''
        code = next((c for word, c in SCRIPTS.items() if word in said), None)
        if code and '"exec"' in json.dumps(body):
            return {'type': 'custom_tool_call', 'id': 'ctc_%d' % self.count, 'call_id': 'call_%d' % self.count, 'name': 'exec', 'input': code, 'status': 'completed'}
        # A script that still runs is waited for, as the pilot does.
        # Also after a message of EveOS that came in between.
        text = json.dumps(last)
        if '[EveOS]' in said:
            text = json.dumps(([x for x in body['input'] if x.get('type', '').endswith('_output')] or [''])[-1])
        cell = re.search(r'Script running with cell ID (\d+)', text)
        if cell:
            return {'type': 'function_call', 'id': 'fc_%d' % self.count, 'call_id': 'call_%d' % self.count, 'name': 'wait', 'arguments': json.dumps({'cell_id': cell[1]}), 'status': 'completed'}
        return {'type': 'message', 'id': 'msg_%d' % self.count, 'role': 'assistant', 'status': 'completed', 'content': [{'type': 'output_text', 'text': 'ok', 'annotations': []}]}

    def first(self, words, since=0):
        """When a request of the pilot's thread first carried these words."""
        for at, b in self.asked:
            if at >= since and '"exec"' in json.dumps(b) and words in json.dumps(b.get('input'), ensure_ascii=False):
                return at, b


PINNED = '11111111-2222-4333-8444-555555555555'
failed = []


def check(name, good, more=''):
    print(('PASS ' if good else 'FAIL ') + name + (' - ' + str(more) if more != '' else ''), flush=True)
    if not good:
        failed.append(name)
    return good


def until(seen, seconds):
    end = time.time() + seconds
    while time.time() < end:
        r = seen()
        if r:
            return r
        time.sleep(.05)
    return seen()


class Bench:
    def __init__(self, record, first, last):
        self.dir = tempfile.mkdtemp(prefix='wake-window-')
        self.model, self.consoles = Model(), []
        self.log, self.go = self.dir + r'\log', self.dir + r'\log\go'
        self.user, self.local, self.home = (self.dir + '\\' + x for x in ('user', 'local', 'home'))
        for d in (self.log, self.user + r'\EveElite', self.local + r'\Programs\OpenAI\Codex\bin', self.home, self.dir + r'\tmp'):
            os.makedirs(d)
        open(self.user + r'\EveElite\AGENTS.md', 'w').write('CANARY_FOLDER')
        json.dump({'OPENAI_API_KEY': 'local-dummy'}, open(self.home + r'\auth.json', 'w'))
        open(self.home + r'\config.toml', 'w').write(
            'model = "gpt-6.3-astra"\nmodel_reasoning_effort = "high"\nservice_tier = "priority"\nopenai_base_url = "http://127.0.0.1:%d/v1"\n'
            'cli_auth_credentials_store = "file"\ncheck_for_update_on_startup = false\n[analytics]\nenabled = false\n'
            '[tui]\nscreen_reader_detection_done = true\nrecap_2026_seen = true\n' % self.model.port)
        self.settings = open(self.home + r'\config.toml').read()
        self.env = {a: b for a, b in os.environ.items() if not re.match('CLAUDE|CODEX|OPENAI|EVEOS', a)}
        self.env.update(USERPROFILE=self.user, LOCALAPPDATA=self.local, CODEX_HOME=self.home, NO_PROXY='127.0.0.1', TERM='xterm-256color',
                        TEMP=self.dir + r'\tmp', TMP=self.dir + r'\tmp', WAKE_BENCH_LOG=self.log, WAKE_ARGS=self.dir + r'\args.txt')
        self.tools = "mcp_servers.eveos_mouse.args=['--bench','%s','%s','%s','%s']" % (record, first, last, self.go)
        # Instead of Codex for the launcher: writes down what it was given.
        source, self.fake = self.dir + r'\fake.cs', self.local + r'\Programs\OpenAI\Codex\bin\codex.exe'
        open(source, 'w').write('class F{static int Main(string[] a){System.IO.File.AppendAllText(System.Environment.GetEnvironmentVariable("WAKE_ARGS"),'
                                'string.Join("\\n",a)+"\\n\\n");return a.Length>0 && a[0]=="app-server"?3:0;}}')
        csc = [os.environ['WINDIR'] + r'\Microsoft.NET\Framework64\v4.0.30319\csc.exe', '/nologo']
        subprocess.run(csc + ['/out:' + self.fake, source], check=True)
        # And instead of PowerShell, which a resume asks for the pinned session. The
        # file of the operator is not read.
        os.makedirs(self.dir + r'\shell')
        open(source, 'w').write('class F{static void Main(){System.Console.WriteLine("%s");}}' % PINNED)
        subprocess.run(csc + ['/out:' + self.dir + r'\shell\powershell.exe', source], check=True)

    def launcher(self, *args, **env):
        """All the lines of arguments the launcher gave to its Codex."""
        if os.path.exists(self.env['WAKE_ARGS']):
            os.remove(self.env['WAKE_ARGS'])
        r = subprocess.run(['cmd.exe', '/d', '/c', *args], cwd=root, env=dict(self.env, EVEOS_STARTER='1', PATH=self.dir + '\\shell;' + os.environ['PATH'], **env), stdin=subprocess.DEVNULL, capture_output=True, timeout=120)
        said = open(self.env['WAKE_ARGS'], encoding='utf-8').read() if os.path.exists(self.env['WAKE_ARGS']) else ''
        calls = [x.split('\n') for x in said.split('\n\n') if x]
        return r.returncode, calls, r.stdout.decode('utf-8', 'replace')

    def codex_args(self, args):
        out = []
        for a in args:
            if a.startswith('mcp_servers.eveos_mouse.command='):
                a = "mcp_servers.eveos_mouse.command='%s'" % bench
            elif a.startswith('mcp_servers.eveos_mouse.args='):
                a = self.tools[:-1] + ",'--blueprint']" if "'--blueprint'" in a else self.tools
            out.append(a)
        return out

    def window(self, args, host=True):
        args = self.codex_args(args)
        c = Console(([bench, '--codex-window'] if host else []) + [codex] + args, self.env, self.user + r'\EveElite')
        self.consoles.append(c)
        return c

    def allow(self, console, seen, seconds):
        """Waits like until and lets every tool run for this session when Codex asks.
        A resumed window asks, the launcher approves the tools only of a new one."""
        asked = set()

        def look():
            new = set(re.findall(r'run tool "(\w+)"\?', re.sub(r'\s+', ' ', console.text()))) - asked - console.allowed
            if new:
                asked.update(new)
                console.allowed.update(new)
                time.sleep(.5)
                console.write('2')
                time.sleep(.3)
                console.write('\r')
            return seen()
        return until(look, seconds), sorted(asked)

    def lines(self, step=None):
        rows = [json.loads(x) for f in glob.glob(self.log + r'\wake-*.jsonl') for x in open(f, encoding='utf-8')]
        return [x for x in rows if step is None or x['step'] == step]

    def play(self, on):
        if on:
            open(self.go, 'w').close()
        elif os.path.exists(self.go):
            os.remove(self.go)

    def context(self):
        """What the last turns ran with, as Codex itself wrote it down."""
        rows = []
        for f in sorted(glob.glob(self.home + r'\sessions\**\*.jsonl', recursive=True), key=os.path.getmtime):
            rows += [json.loads(x)['payload'] for x in open(f, encoding='utf-8') if '"turn_context"' in x]
        keys = 'cwd approval_policy approvals_reviewer sandbox_policy permission_profile model effort summary personality collaboration_mode'.split()
        return [{x: r.get(x) for x in keys} for r in rows]

    def close(self):
        for c in self.consoles:
            left = family(c.pid) if not c.ended() else []
            c.cross()
            if not c.ended(6):
                for pid, _, _ in left:
                    subprocess.run(['taskkill', '/f', '/pid', str(pid)], capture_output=True)
        self.model.server.shutdown()
        # The last tools let go of their files a little later.
        # Codex keeps read-only files in its home.
        def force(do, path, _):
            os.chmod(path, stat.S_IWRITE)
            do(path)

        def gone():
            try:
                shutil.rmtree(self.dir, onerror=force)
            except OSError:
                pass
            return not os.path.exists(self.dir)
        until(gone, 10)


def named(tools, prefix=''):
    out = []
    for t in tools or []:
        name = prefix + (t.get('name') or 'type:' + str(t.get('type')))
        out += named(t['tools'], name + '.') if t.get('tools') else [name]
    return out


def shape(body):
    """The request without what differs from one session to the next."""
    b = {x: body.get(x) for x in ('model', 'reasoning', 'service_tier', 'instructions', 'tools', 'tool_choice', 'parallel_tool_calls', 'text')}
    text = json.dumps([b, [x for x in body['input'] if x.get('role') != 'user' or 'HELLO' not in json.dumps(x)]], ensure_ascii=False, sort_keys=True)
    return re.sub(r'- (mcp__)?codex_tui[^\\]*|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f-]{22}|"create_time": [\d.]+', '#', text)


def main(record, first, last):
    b, seen = Bench(os.path.abspath(record), first, last), []
    try:
        start = r'cmd_runners\pilot\Start-Astra-Mouse.cmd'
        code, plain, _ = b.launcher(start, '--debug', '--blueprint', '--direct')
        check('launcher, --direct', code == 0 and len(plain) == 1, 'exit %s' % code)
        plain = plain[-1]
        code, calls, said = b.launcher(start, '--debug', '--blueprint')
        servers = [x for x in calls if x[0] == 'app-server']
        check('a server that does not start ends in the direct launch', code == 0 and calls[-1] == plain and len(servers) == 3 and 'Plain launch' in said, 'servers tried %d' % len(servers))

        # The pinned session, as the Starter resumes it.
        again = r'cmd_runners\pilot\Resume-Astra-Mouse.cmd'
        resumed = {}
        for fight in (True, False):
            code, calls, _ = b.launcher(again, '--debug', *(['--blueprint'] if fight else []), '--direct')
            r = resumed[fight] = calls[-1]
            check('resume launcher, ' + ('fight with the reflex' if fight else 'ordinary'), code == 0 and len(calls) == 1 and r[0] == 'resume' and r[-1] == PINNED and
                  r[r.index('--sandbox') + 1] == 'read-only' and [x for x in r if 'blueprint' in x] == [x for x in r if fight and x.startswith('mcp_servers.eveos_mouse.args=')], '%d arguments' % len(r))
        for name, args, env in (('an old trial', ['--blueprint', '--reflex-Combat15'], {}), ('an old trial first', ['--reflex-PvE120+MWD', '--blueprint'], {}),
                                ('a mission', ['--blueprint', '--shadow-03'], {}), ('the engineering session', ['--blueprint'], {'EVEOS_THREAD': PINNED})):
            code, calls, _ = b.launcher(again, '--debug', *args, **env)
            check('refused: the fight with ' + name, code == 2 and not calls, 'exit %s' % code)

        # Side by side: the direct window and the window on the server.
        began = []
        for host in (False, True):
            t = time.time()
            began.append(t)
            c = b.window(plain, host)
            until(lambda: b'gpt-6.3-astra' in c.raw, 25)
            time.sleep(3)
            c.say('HELLO')
            got = until(lambda: b.model.first('HELLO', t), 25)
            if not check('the window answers, ' + ('server' if host else 'direct'), got, '' if got else c.text()[-600:]):
                return
            seen.append(got[1])
            time.sleep(1)
            if not host:
                c.cross()
                c.ended(6)
        context = b.context()
        check('same approvals, sandbox, model and effort', context[0] == context[-1], json.dumps({x: context[-1][x] for x in ('model', 'effort', 'approval_policy')}))
        # The only line that differs names the panel of Codex itself, not a tool of EveOS.
        check('same request to the model', shape(seen[0]) == shape(seen[1]), '%d and %d characters, AGENTS.md %s' % (len(shape(seen[0])), len(shape(seen[1])), 'CANARY_FOLDER' in shape(seen[1])))
        mine = [until(lambda: next((m[1].split() for at, x in b.model.asked if at >= t for m in [re.search(r'TOOLS (\w[^"]*?) END', json.dumps(x['input']))] if m), None), 9) or [] for t in began]
        eveos = [[x for x in one if 'eveos' in x] for one in mine]
        check('same tools', eveos[0] == eveos[1] and 'mcp__eveos_mouse__press_key' in eveos[0], '%d of EveOS, others: %s / %s' % (len(eveos[0]), *[[x for x in one if 'eveos' not in x and 'codex_tui' not in x][:9] for one in mine]))

        # Idle: a new turn. The thread is known from her own call of a tool.
        check('no message before her first call', not b.lines('bound'))
        c.say('BIND')
        until(lambda: b.lines('eyes_open') or b.lines('baseline_empty'), 20)
        time.sleep(4)
        t = time.time()
        b.play(True)
        got = until(lambda: b.model.first('[EveOS] В Overview враг', t), 20)
        row = until(lambda: b.lines('accepted'), 3)
        check('idle: wakes her by a new turn', got and row and row[-1]['how'] == 'start', row and '%d ms after the picture' % row[-1]['afterMs'])
        check('the window shows it', until(lambda: '[EveOS]' in c.text(), 5))
        check('a woken turn has the same rights', b.context()[-1] == context[-1])
        b.play(False)
        # The list is empty again for longer than the pause of the rule.
        until(lambda: b.lines('list_empty'), 20)

        # In the middle of a gesture.
        n, t = len(b.lines('accepted')), time.time()
        c.say('FLY')
        until(lambda: os.path.exists(b.go + '.effects'), 20)
        b.play(True)
        until(lambda: len(b.lines('accepted')) > n, 20)
        done = until(lambda: b.model.first('GESTURE 2', t), 30)
        rows = b.lines('accepted')
        text = json.dumps(done[1]['input'], ensure_ascii=False) if done else ''
        held = re.findall(r'GESTURE (\d) completed=(\w+) released=(\w+) held=(\d+)', text)
        check('in a gesture: joins the turn', len(rows) == n + 1 and rows[-1]['how'] == 'steer', rows[-1])
        check('all gestures whole', done and len(held) == 3 and all(x[1] == x[2] == 'true' and int(x[3]) >= 2990 for x in held), held or re.findall(r'GESTURE \d.{0,150}', text))
        effects = [x.split() for x in open(b.go + '.effects')]
        inside = [(a[0], z[0]) for a, z in zip(effects, effects[1:]) if a[1] == 'key.down' and z[1] == 'key.up' and a[0][:23] < rows[-1]['utc'][:23] < z[0][:23]]
        check('accepted while a key was down', len(inside) == 1, inside or rows[-1]['utc'])
        check('she got the message in this turn', b.model.first('[EveOS] В Overview враг', t))
        b.play(False)

        # The server dies. It comes back, the window finds it again.
        old = [x for x in family(c.pid) if x[2] == 'codex.exe']
        server = [x[0] for x in old if any(y[1] == x[0] and y[2] == 'WakeTests.exe' for y in family(c.pid))]
        subprocess.run(['taskkill', '/f', '/pid', str(server[0])], capture_output=True)
        check('a dead server comes back', until(lambda: b.lines('server_back'), 25), [x.get('reason') for x in b.lines('server_lost')])
        time.sleep(4)
        t = time.time()
        c.say('BIND')
        check('the window goes on', until(lambda: b.model.first('BIND', t), 25), '' if b.model.first('BIND', t) else c.text()[-500:])
        until(lambda: len(b.lines('bound')) > 1, 20)
        time.sleep(4)
        n, t = len(b.lines('accepted')), time.time()
        b.play(True)
        check('messages go on', until(lambda: len(b.lines('accepted')) > n, 20) and until(lambda: b.model.first('[EveOS] В Overview враг', t), 5))
        b.play(False)

        # Another session in the same window. The old one is still on the server.
        time.sleep(9)
        c.say('/new')
        time.sleep(4)
        n, asked = len(b.lines('accepted')), len(b.model.asked)
        b.play(True)
        check('after /new the old session sleeps', until(lambda: b.lines('refused'), 20) and b.lines('refused')[-1]['reason'] == 'another_session' and len(b.lines('accepted')) == n and len(b.model.asked) == asked)
        b.play(False)

        # The cross: nothing stays.
        before = family(c.pid)
        c.cross()
        time.sleep(4)
        left = [x for x in before for y in family(x[0]) if y[0] == x[0] and y[2] == x[2]]
        check('the cross ends the server and the tools', len(before) >= 4 and not left, '%s, left %s' % (sorted(set(x[2] for x in before)), left))
        check('settings of Codex untouched', open(b.home + r'\config.toml').read() == b.settings)

        # The same thread again.
        thread = b.lines('bound')[0]['thread']
        t, n = time.time(), len(b.lines('accepted'))
        # Somebody used it with wider rights in between.
        rest, closed = (resumed[x][:-1] + [thread] for x in (True, False))
        wide = rest[:]
        wide[wide.index('--sandbox') + 1] = 'danger-full-access'
        c = b.window(wide, False)
        until(lambda: b'gpt-6.3-astra' in c.raw, 25)
        time.sleep(3)
        c.say('HELLO')
        until(lambda: b.model.first('HELLO', t), 15)
        time.sleep(1)
        c.cross()
        c.ended(6)
        t, had = time.time(), b.context()[-1]['sandbox_policy']
        c = b.window(rest)
        until(lambda: b'gpt-6.3-astra' in c.raw, 25)
        time.sleep(3)
        c.say('BIND')
        got = until(lambda: b.model.first('BIND', t), 25)
        check('resume: the same thread', got and 'HELLO' in json.dumps(got[1]['input']) and b.context()[-1]['effort'] == 'low', '' if got else c.text()[-600:])
        b.allow(c, lambda: len(b.lines('bound')) > 2, 15)
        now = b.context()[-1]['sandbox_policy']
        check('resume: narrowed like the direct launch', now['type'] == 'read-only', '%s before' % had['type'])
        time.sleep(4)
        b.play(True)
        check('resume: a message', until(lambda: len(b.lines('accepted')) > n, 20) and b.lines('accepted') and b.lines('bound')[-1]['thread'] == thread)
        def fight():
            t = time.time()
            c.say('FIGHT')
            m, asked = b.allow(c, lambda: next((m for at, x in b.model.asked if at >= t for m in [re.search(r'FIGHT (input=\w+ start=\w+) END', json.dumps(x['input'][-3:]))] if m), None), 25)
            return m[1] if m else c.text()[-600:], asked
        got, asked = fight()
        check('resume: Codex asks before the first use, as for any tool', asked == ['combat_blueprint'], asked)
        check('resume in the mode of the fight: open', got == 'input=open start=blueprint_refused', got)
        check('the fight changes no rights', b.context()[-1]['sandbox_policy'] == now)
        b.play(False)
        c.cross()
        c.ended(6)
        # The same chat without the mode. It had the fight open a moment ago.
        t = time.time()
        c = b.window(closed)
        until(lambda: b'gpt-6.3-astra' in c.raw, 25)
        time.sleep(3)
        got, _ = fight()
        same = b.model.first('FIGHT', t)
        check('the same chat resumed without the mode: closed', got == 'input=closed start=input_closed' and same and 'input=open' in json.dumps(same[1]['input']), got)
        check('no other refusal, no token in the log', len(b.lines('refused')) == 1 and '"token' not in json.dumps(b.lines()).lower(), sorted(set(x['step'] for x in b.lines())))
    except Exception as e:
        check('no surprise', False, repr(e))
    finally:
        if failed and os.environ.get('WAKE_KEEP'):
            json.dump(seen, open(os.environ['WAKE_KEEP'] + r'\requests.json', 'w'))
            json.dump(b.lines(), open(os.environ['WAKE_KEEP'] + r'\log.json', 'w'), indent=0)
        b.close()
        print('ALL PASS' if not failed else '%d FAILED' % len(failed))


if __name__ == '__main__':
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
    sys.exit(1 if failed else 0)
