"""Run with Python 3 and playwright installed, using Chromium on PATH."""
from pathlib import Path
from shutil import which
from playwright.sync_api import sync_playwright

page_file = Path(__file__).resolve().parents[1] / "web" / "index.html"
with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=which("chromium"))
    page = browser.new_page()
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.add_init_script("""
        window.messages = [];
        const channel = new EventTarget();
        window.chrome.webview = channel;
        window.reply = (type, data) =>
            channel.dispatchEvent(new MessageEvent('message', {data:{type,data}}));
        channel.postMessage = msg => {
            messages.push(msg);
            if (messages.length === 1 && msg.type === 'size')
                queueMicrotask(() => reply('reset'));
        };
    """)
    # Serve only bundled assets in memory, with no network requests.
    assets = {"/" + f.name: f for f in page_file.parent.iterdir() if f.is_file()}
    page.route("https://terminal.invalid/**", lambda route: route.fulfill(
        path=assets[route.request.url.split("?")[0].removeprefix("https://terminal.invalid")]))
    page.goto("https://terminal.invalid/index.html")
    page.set_default_timeout(4000)
    def wait_until(expression):
        for _ in range(100):
            if page.evaluate(expression):
                return
            page.wait_for_timeout(40)
        raise AssertionError(expression)

    wait_until("messages.length >= 2")
    assert page.evaluate("messages[0].type === 'size' && messages[0].cols > 1 && messages[0].rows > 1")

    def check_input(expected):
        actual = page.evaluate("messages.filter(m=>m.type==='input').map(m=>m.data).join('')")
        assert actual == expected, (actual, expected)

    for shortcut in ("Control+v", "Control+Shift+v", "Shift+Insert"):
        page.keyboard.press(shortcut)
        assert page.evaluate("messages.filter(m=>m.type==='paste').length") == 1
        check_input("")
        page.evaluate("reply('paste','外部から貼り付け')")
        check_input("外部から貼り付け")
        page.evaluate("window.messages=messages.filter(m=>!['input','paste'].includes(m.type))")

    # No click or explicit focus before typing.
    page.keyboard.type("echo first")
    page.keyboard.press("Enter")
    check_input("echo first\r")
    page.set_viewport_size({"width":740, "height":440})
    wait_until("messages.some(m=>m.type==='size' && m.cols < messages[0].cols)")
    page.keyboard.insert_text("日本語")
    check_input("echo first\r日本語")
    page.keyboard.press("Control+Shift+v")
    assert page.evaluate("messages.filter(m=>m.type==='paste').length") == 1
    check_input("echo first\r日本語")
    page.evaluate("reply('paste', 'test')")
    check_input("echo first\r日本語test")
    page.evaluate("document.activeElement.blur(); reply('reset')")
    page.keyboard.type("x")
    check_input("echo first\r日本語testx")
    page.evaluate(r"""() => new Promise(done => t.write(
        'private\r\n' + '\r\n'.repeat(t.rows) + '\x1b[31m公開ABC\x1b[0m', done))""")
    snapshot = page.evaluate("shareSnapshot()")
    assert not snapshot["selected"] and snapshot["text"].strip() == "公開ABC", snapshot
    page.evaluate("t.select(4, t.buffer.active.baseY + t.buffer.active.cursorY, 3)")
    assert page.evaluate("shareSnapshot()") == {"selected": True, "text": "ABC"}
    print("PASS viewport isolation, ANSI, selection")
    page.evaluate("t.clearSelection(); t.focus(); reply('liveReset','A'); reply('out','prompt> ')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data==='prompt>')")
    page.keyboard.press("ArrowUp")
    page.evaluate(r"reply('out','OLD_SECRET')")
    page.wait_for_timeout(320)
    assert page.evaluate("live.mode==='auto'")
    page.keyboard.type('x')
    page.evaluate(r"reply('out','\r\x1b[2Kprompt> ok')")
    page.keyboard.press('Enter')
    page.evaluate(r"reply('out','\r\nresult\r\n')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data.includes('result'))")
    page.evaluate("reply('liveResume')")
    page.keyboard.type("x")
    page.evaluate(r"reply('out','x')")
    page.keyboard.press("Enter")
    page.evaluate(r"reply('out','\x1b[2;1Hcursor-result')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data.includes('cursor-result')) && !live.mode")
    page.keyboard.type("y")
    page.evaluate(r"reply('out','OLD_SECRET\r\nredraw')")
    assert page.evaluate("live.mode==='auto'")
    page.keyboard.press("Enter")
    page.evaluate(r"reply('out','\r\nafter-redraw')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data==='after-redraw') && !live.mode")
    page.evaluate("reply('liveInsert'); reply('out','OLD_SECRET')")
    page.keyboard.press('Control+c')
    page.evaluate(r"reply('out','^C\r\nnext>')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data==='next>')")
    page.keyboard.press('Control+r')
    page.evaluate("reply('out','OLD_SECRET')")
    page.keyboard.press('Enter')
    page.evaluate(r"reply('out','\r\n')")
    page.wait_for_timeout(350)
    assert page.evaluate("live.mode==='hold'")
    page.evaluate("reply('liveResume'); reply('paste','OLD_SECRET'); reply('out','OLD_SECRET')")
    assert page.evaluate("live.mode==='auto'")
    page.evaluate("reply('liveHold'); reply('out','OLD_SECRET'); reply('liveResume'); reply('out','safe')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data==='safe')")
    assert page.evaluate("messages.filter(m=>m.type==='liveFrame').every(m=>!m.data.includes('OLD_SECRET'))")
    page.evaluate("document.dispatchEvent(new CompositionEvent('compositionstart'))")
    assert page.evaluate("live.mode==='auto'")
    page.keyboard.press('Enter')
    assert page.evaluate("!live.waiting")
    page.evaluate("document.dispatchEvent(new CompositionEvent('compositionend')); reply('liveResume')")
    page.evaluate(r"reply('paste','first\nsecond')")
    page.evaluate(r"reply('out','line-one\r\nline-two\r\nlast')")
    page.wait_for_timeout(350)
    assert page.evaluate("live.mode==='auto' && !messages.some(m=>m.type==='liveFrame' && m.data.includes('line-one'))")
    page.keyboard.press("Enter")
    page.evaluate(r"reply('out','\r\nline-three\r\n')")
    wait_until("messages.some(m=>m.type==='liveFrame' && m.data.includes('line-one') && m.data.includes('line-two') && m.data.includes('line-three')) && !live.mode")
    page.evaluate(r"reply('liveReset','again'); reply('paste','first\nsecond\n'); reply('out','first\r\n'); reply('out','second\r\n')")
    wait_until("messages.some(m=>m.id==='again' && m.data.includes('first') && m.data.includes('second')) && !live.mode")
    page.evaluate("reply('liveHold')")
    page.evaluate("reply('liveReset','review'); reply('out','OLD_SECRET')")
    assert page.evaluate("live.mode==='hold'")
    page.wait_for_timeout(300)
    assert page.evaluate("!messages.some(m=>m.type==='liveFrame' && m.id==='review')")
    page.evaluate("reply('liveResume'); reply('out','new draft')")
    wait_until("messages.some(m=>m.id==='review' && m.data==='new draft')")
    page.evaluate("reply('liveReset','')")
    for ending in ("", "\r\n"):
        key = "review-auto" if ending else "review-enter"
        page.evaluate(r"""([key,ending])=>{
          reply('reviewReset',key);
          reply('out','prior\r\n');
          reply('paste','one\r\ntwo\r\nthree'+ending);
          reply('out','one\r\n');
          reply('out','two\r\nthree');
        }""", [key,ending])
        if not ending:
            page.wait_for_timeout(350)
            assert page.evaluate("live.mode==='auto' && !messages.some(m=>m.id==='review-enter' && m.data.includes('three'))")
            page.keyboard.press('Enter')
        page.evaluate(r"reply('out','\r\ndone')")
        wait_until(f"live.review && messages.some(m=>m.id==='{key}' && m.type==='liveFrame' && m.data.includes('prior\\none\\ntwo\\nthree\\ndone'))")
    print("PASS multiline review with and without trailing CRLF")
    page.evaluate("reply('reviewReset','draft'); reply('out','initial')")
    wait_until("messages.some(m=>m.id==='draft' && m.data==='initial')")
    page.keyboard.press("Control+r")
    page.evaluate(r"reply('out','OLD_SECRET\r\nsearch')")
    page.wait_for_timeout(320)
    assert page.evaluate("live.mode==='auto'")
    page.keyboard.press("Enter")
    page.evaluate(r"reply('out','\r\nresult')")
    wait_until("messages.some(m=>m.id==='draft' && m.data==='result')")
    page.keyboard.press('ArrowUp')
    page.evaluate(r"reply('out','OLD_SECRET')")
    page.wait_for_timeout(320)
    page.keyboard.press("Enter")
    page.evaluate(r"reply('out','\r\x1b[2Kcorrected\r\nfinished')")
    wait_until("messages.some(m=>m.id==='draft' && m.data.includes('corrected'))")
    assert page.evaluate("messages.filter(m=>m.id==='draft').every(m=>m.type==='liveFrame' && !m.data.includes('OLD_SECRET'))")
    page.evaluate("reply('liveReset','full'); reply('liveHold'); reply('reviewReset','fresh'); reply('out','ready')")
    wait_until("messages.some(m=>m.id==='fresh' && m.data==='ready')")
    page.keyboard.press("ArrowUp")
    assert page.evaluate("live.review && live.mode==='auto'")
    page.evaluate("reply('out','OLD_SECRET'); reply('liveReset','confirmed')")
    page.evaluate(r"live.input('\x1b[1;1R'); reply('out','public output')")
    wait_until("messages.some(m=>m.id==='confirmed' && m.data==='public output')")
    assert page.evaluate("live.mode==='' && !live.review")
    page.keyboard.type("x")
    assert page.evaluate("live.mode==='auto'")
    page.evaluate("reply('liveReset','')")
    print("PASS confirmed full live starts immediately with clean buffer and protects subsequent edits")
    print("PASS private draft startup, search, history edits and transition from full hold")
    print("PASS live edit, history, Enter, cancel, search, paste, direct insertion and manual hold")
    page.evaluate(r"""() => new Promise(done => {
        t.reset(); t.write('outside\r\n'+'\r\n'.repeat(t.rows)+'visible\r\nPS> ',done);
    })""")
    page.evaluate("reply('liveReset','excluded'); reply('out','after start')")
    wait_until("messages.some(m=>m.id==='excluded' && m.data==='after start')")
    assert page.evaluate("messages.every(m=>m.id!=='excluded' || !m.data.includes('visible'))")
    page.evaluate(r"""() => new Promise(done => t.write('\r\x1b[2KPS> ', done))""")
    page.evaluate("reply('reviewStart','seed')")
    wait_until(r"messages.some(m=>m.id==='seed' && m.data.trimStart()==='visible\nPS> ')")
    page.evaluate("reply('out','echo ok')")
    wait_until("messages.some(m=>m.id==='seed' && m.data.endsWith('PS> echo ok'))")
    page.evaluate("reply('reviewReset','next'); reply('out','next command')")
    wait_until("messages.some(m=>m.id==='next' && m.data==='next command')")
    page.evaluate("reply('liveStart','seedfull')")
    wait_until("messages.some(m=>m.id==='seedfull' && m.type==='liveFrame' && m.data.includes('PS> echo ok') && !m.data.includes('outside'))")
    print("PASS initial screen, prompt location, draft boundary and scrollback isolation")
    page.evaluate("reply('reviewReset','before'); reply('out','discarded'); reply('reviewReset','after'); reply('out','fresh')")
    wait_until("messages.some(m=>m.id==='after' && m.data==='fresh')")
    page.wait_for_timeout(320)
    assert page.evaluate("messages.filter(m=>m.id==='after').every(m=>!m.data.includes('discarded'))")
    assert page.evaluate("shareSnapshot().text.includes('discarded')")
    print("PASS draft discard isolates pending output and retains local terminal")
    assert not errors, errors
    browser.close()
    print("PASS startup, resize, Unicode insertion, paste, reset focus")
