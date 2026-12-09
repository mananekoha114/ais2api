// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// The embedded SpiderMonkey, the Firefox-shaped host and the BotGuard
// lifecycle, offline: a stand-in interpreter takes the place of Google's.
#ifdef AIS2API_HAS_SPIDERMONKEY
#include "../waa/src/host.hpp"
#include "ais2api/waa/runtime.hpp"
#include <catch2/catch_test_macros.hpp>
#include <catch2/matchers/catch_matchers_string.hpp>
#include <condition_variable>
#include <future>
#include <mutex>
#include <thread>

using namespace ais2api;
using namespace std::chrono_literals;
using Catch::Matchers::ContainsSubstring;
namespace js = waa::js;
namespace {
std::string text_of(const js::Value &value) {
    switch (value.kind) {
    case js::Kind::undefined: return "undefined";
    case js::Kind::null: return "null";
    case js::Kind::boolean: return value.boolean ? "true" : "false";
    case js::Kind::number: {
        const auto whole = static_cast<long long>(value.number);
        return static_cast<double>(whole) == value.number ? std::to_string(whole) : std::to_string(value.number);
    }
    case js::Kind::string: return value.string;
    case js::Kind::handle: return "[object]";
    }
    return {};
}

// A loop thread to run engine code on, as the runtime does.
struct Thread {
    waa::EventLoop loop;
    // Runs `body` on the loop's thread and returns, or rethrows, its outcome.
    template <typename Body> auto run(Body body) -> decltype(body()) {
        auto task = std::make_shared<std::packaged_task<decltype(body())()>>(std::move(body));
        auto outcome = task->get_future();
        REQUIRE(loop.post([task] { (*task)(); }));
        return outcome.get();
    }
};

// A bare context with one global.
struct Engine : Thread {
    std::unique_ptr<js::Context> context;
    js::Handle global = 0;
    explicit Engine(std::string_view timezone = "UTC") {
        run([&] {
            js::set_locale_override("en-US");
            context = std::make_unique<js::Context>(64u << 20, "en-US");
            loop.cleanup = [this] { context.reset(); };
            global = context->new_global(0, timezone);
        });
    }
    ~Engine() { loop.join(); }
    js::Value evaluate(std::string_view source, std::string_view name = "https://example.test/page.js") {
        return run([&] { return context->evaluate(global, source, name); });
    }
    std::string text(std::string_view source) { return text_of(evaluate(source)); }
};

waa::Profile page_profile() {
    waa::Profile profile;
    profile.page_url = "https://aistudio.google.com/prompts/new_chat?model=test#top";
    profile.locale = "en-US";
    profile.timezone = "Asia/Tokyo";
    profile.window = {{"innerWidth", 1280}, {"innerHeight", 720}, {"outerWidth", 1296}, {"outerHeight", 808}, {"devicePixelRatio", 1.25}};
    profile.navigator = {{"userAgent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:158.0) Gecko/20100101 Firefox/158.0"},
                         {"hardwareConcurrency", 8}};
    profile.screen = {{"width", 1920}, {"height", 1080}};
    return profile;
}

// The Firefox host with its top realm, without a BotGuard program.
struct Page : Thread {
    std::unique_ptr<waa::Agent> agent;
    std::mutex mutex;
    std::vector<std::string> image_loads;
    explicit Page(waa::Profile profile = page_profile()) {
        run([&] {
            const auto load_image = [this](std::string_view url, std::stop_token) {
                std::lock_guard lock(mutex);
                image_loads.emplace_back(url);
                return true;
            };
            agent = std::make_unique<waa::Agent>(loop, std::move(profile), load_image, nullptr, loop.closed());
            loop.cleanup = [this] { agent->close(); };
            loop.after_task = [this] { agent->after_task(); };
            try {
                agent->top = &agent->install_realm("top", 0);
            } catch (const js::Exception &exception) {
                agent->release(exception);
                throw std::runtime_error(exception.what());
            }
        });
    }
    ~Page() {
        loop.join();
        agent.reset();
    }
    // Evaluates a page script as one task.
    std::string text(std::string_view source) {
        return run([&] {
            try {
                const auto value = agent->evaluate(agent->top->global, source, "https://example.test/page.js");
                agent->context().release(value);
                return text_of(value);
            } catch (const js::Exception &exception) {
                agent->release(exception);
                throw std::runtime_error(exception.what());
            }
        });
    }
    // Lets the timers and tasks due within `wait` run.
    void idle(std::chrono::milliseconds wait) {
        std::promise<void> done;
        loop.schedule(wait, [&] { done.set_value(); });
        done.get_future().wait();
    }
    void settle() {
        std::promise<void> done;
        loop.post([&] { agent->when_settled([&] { done.set_value(); }); });
        REQUIRE(done.get_future().wait_for(10s) == std::future_status::ready);
    }
};

// A stand-in for Google's interpreter: the same entry point and callbacks,
// with a snapshot that reports what it was given and what the page shows.
constexpr std::string_view interpreter = R"js(
globalThis.standIn = {
  a(program, ready, flag, unused, callback, signals, stored, second, loggers) {
    globalThis.started = JSON.stringify([program, flag, typeof callback, signals, stored === undefined ? null : stored, second, loggers.length]);
    if (program === 'log') {
      globalThis.log = [];
      for (const type of ['pointerover', 'pointerout', 'pointermove', 'pointerdown', 'pointerup', 'mouseover', 'mouseout', 'mousemove',
                          'mousedown', 'mouseup', 'click', 'focusin', 'focusout'])
        document.addEventListener(type, event => log.push(event.type + (event.isTrusted ? '' : '!')), true);
    }
    if (program === 'metrics') {
      callback(5, true, false, 1);
      loggers[0]('x', 7);
      loggers[1](3);
      loggers[2](9);
      loggers[3]('n', 2);
    }
    const snapshot = (deliver, options) => {
      if (program === 'log') return deliver(log.splice(0).join() + '|' + navigator.userActivation.hasBeenActive);
      const box = document.querySelector('ms-prompt-box');
      const bound = options[0] === undefined ? 'unbound' : options[0].content;
      const reply = () => deliver('!' + bound + '|' + (box ? box.querySelector('textarea').value : 'no box') + '|' + (globalThis.clicks || 0));
      if (program === 'slow') setTimeout(reply, 20);
      else if (program !== 'silent') reply();
    };
    document.addEventListener('click', () => { globalThis.clicks = (globalThis.clicks || 0) + 1; }, true);
    ready(snapshot, () => { globalThis.shutDown = true; });
  },
};
)js";

waa::Options options_for(std::string program, std::string_view source = interpreter) {
    waa::Options options;
    options.challenge.program = std::move(program);
    options.challenge.global_name = "standIn";
    options.challenge.interpreter_hash = waa::interpreter_hash(source);
    options.interpreter = std::string(source);
    options.profile = page_profile();
    return options;
}
std::string error_of(const std::function<void()> &body) {
    try {
        body();
    } catch (const Error &error) {
        return std::to_string(error.status) + " " + error.code + ": " + error.what();
    }
    return "no error";
}
} // namespace

TEST_CASE("SpiderMonkey evaluates scripts and hands values across", "[waa][spidermonkey]") {
    Engine engine;
    CHECK(engine.text("1 + 1") == "2");
    CHECK(engine.text("'a' + 'b'") == "ab");
    CHECK(engine.text("0.5") == std::to_string(0.5));
    CHECK(engine.text("true") == "true");
    CHECK(engine.text("null") == "null");
    CHECK(engine.text("undefined") == "undefined");
    CHECK(engine.text("({})") == "[object]");
    // UTF-8 on this side, UTF-16 in the script.
    CHECK(engine.text("'\xC3\xA9\xF0\x9F\x98\x80'.length") == "3");
    CHECK(engine.text("'\\u00e9\\u{1F600}'") == "\xC3\xA9\xF0\x9F\x98\x80");
    CHECK(engine.text("typeof Intl.DateTimeFormat") == "function");

    engine.run([&] {
        auto &context = *engine.context;
        const auto object = context.new_object(engine.global);
        context.set(object, "name", js::Value::of(std::string("value")));
        context.set(object, "count", js::Value::of(3.0));
        CHECK(text_of(context.get(object, "name")) == "value");
        CHECK(text_of(context.get(object, "count")) == "3");
        CHECK(text_of(context.get(object, "missing")) == "undefined");
        const auto parsed = context.parse_json(engine.global, R"({"list":[1,2,3]})");
        REQUIRE(parsed.kind == js::Kind::handle);
        context.set(engine.global, "parsed", parsed);
        context.gc();
        context.gc(true);
        // Rooted handles survive a collection.
        CHECK(text_of(context.get(object, "name")) == "value");
        context.release(object);
        context.release(parsed);
    });
    CHECK(engine.text("parsed.list.length") == "3");
}

TEST_CASE("A script's exception arrives with its message, stack and place", "[waa][spidermonkey]") {
    Engine engine;
    engine.run([&] {
        try {
            engine.context->evaluate(engine.global, "\nfunction fail() { throw new TypeError('boom'); }\nfail();", "https://example.test/fail.js");
            FAIL("no exception");
        } catch (const js::Exception &exception) {
            CHECK_THAT(exception.message, ContainsSubstring("boom"));
            CHECK_THAT(exception.stack, ContainsSubstring("fail@https://example.test/fail.js:2:"));
            CHECK(exception.filename == "https://example.test/fail.js");
            CHECK(exception.line == 2);
            CHECK(exception.value != 0);
            engine.context->release(exception.value);
        }
    });
    // The context goes on working.
    CHECK(engine.text("new Error('x').stack.split('\\n')[0]") == "@https://example.test/page.js:1:1");
}

TEST_CASE("Native functions take arguments, return values and throw", "[waa][spidermonkey]") {
    Engine engine;
    engine.run([&] {
        auto &context = *engine.context;
        const auto define = [&](std::string_view name, unsigned arity, js::Native native) {
            const auto function = context.new_function(engine.global, name, arity, std::move(native));
            context.set(engine.global, name, js::Value::object(function));
            context.release(function);
        };
        define("add", 2, [](js::Call &call) { call.set_return(js::Value::of(call.arg_number(0) + call.arg_number(1))); });
        define("greet", 1, [](js::Call &call) { call.set_return(js::Value::of("hello " + call.arg_string(0))); });
        define("reversed", 1, [](js::Call &call) {
            auto bytes = call.arg_bytes(0);
            if (!bytes) throw js::Throw{"TypeError", "not bytes"};
            call.return_bytes(std::string(bytes->rbegin(), bytes->rend()));
        });
        define("refuse", 0, [](js::Call &) { throw js::Throw{"RangeError", "out of range"}; });
        define("broken", 0, [](js::Call &) { throw std::runtime_error("host failure"); });
    });
    CHECK(engine.text("add(2, 3)") == "5");
    CHECK(engine.text("add.length + ':' + add.name") == "2:add");
    CHECK(engine.text("greet('w\\u00f6rld')") == "hello w\xC3\xB6rld");
    CHECK(engine.text("Array.from(new Uint8Array(reversed(new Uint8Array([1, 2, 3])))).join()") == "3,2,1");
    CHECK(engine.text("Array.from(new Uint8Array(reversed(new Uint8Array([1, 2, 3, 4]).subarray(1, 3)))).join()") == "3,2");
    CHECK(engine.text("try { reversed('text') } catch (error) { (error instanceof TypeError) + ':' + error.message }") == "true:not bytes");
    CHECK(engine.text("try { refuse() } catch (error) { (error instanceof RangeError) + ':' + error.message }") == "true:out of range");
    CHECK(engine.text("try { broken() } catch (error) { error.constructor.name + ':' + error.message }") == "Error:host failure");
}

TEST_CASE("Microtasks wait for a checkpoint", "[waa][spidermonkey]") {
    Engine engine;
    engine.evaluate("globalThis.order = ['script']; Promise.resolve().then(() => order.push('microtask')); order.push('end');");
    CHECK(engine.text("order.join()") == "script,end");
    engine.run([&] { engine.context->run_jobs(); });
    CHECK(engine.text("order.join()") == "script,end,microtask");
}

TEST_CASE("A running script is interrupted from another thread", "[waa][spidermonkey]") {
    Engine engine;
    std::jthread interrupter([&] {
        std::this_thread::sleep_for(200ms);
        engine.context->interrupt();
    });
    CHECK_THROWS(engine.evaluate("for (;;) {}"));
    CHECK(engine.text("1 + 1") == "2");
}

TEST_CASE("A realm has its own time zone, and the context its locale", "[waa][spidermonkey]") {
    Engine engine("Asia/Tokyo");
    CHECK(engine.text("Intl.DateTimeFormat().resolvedOptions().timeZone") == "Asia/Tokyo");
    CHECK(engine.text("new Date(0).getHours()") == "9");
    CHECK(engine.text("Intl.DateTimeFormat().resolvedOptions().locale") == "en-US");
    CHECK(engine.text("(1234.5).toLocaleString()") == "1,234.5");
}

TEST_CASE("The account's locale is the default, and other locales stay themselves", "[waa][spidermonkey]") {
    auto profile = page_profile();
    profile.locale = "de-DE";
    Page page(std::move(profile));
    CHECK(page.text("Intl.DateTimeFormat().resolvedOptions().locale") == "de-DE");
    CHECK(page.text("(1234.5).toLocaleString()") == "1.234,5");
    CHECK(page.text("const locale = new Intl.Locale('fr-FR'); [locale.language, locale.region, locale.baseName].join()") == "fr,FR,fr-FR");
    CHECK(page.text("new Intl.NumberFormat('en-US').format(1234.5)") == "1,234.5");
}

TEST_CASE("The host looks like a Firefox page", "[waa][spidermonkey]") {
    Page page;
    CHECK(page.text("[typeof window, typeof document, typeof navigator, window === globalThis, window.top === window].join()") ==
          "object,object,object,true,true");
    CHECK(page.text("location.href") == "https://aistudio.google.com/prompts/new_chat?model=test#top");
    CHECK(page.text("[location.origin, location.pathname, location.search, location.hash].join(' ')") ==
          "https://aistudio.google.com /prompts/new_chat ?model=test #top");
    CHECK(page.text("navigator.userAgent") == "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:158.0) Gecko/20100101 Firefox/158.0");
    CHECK(page.text("[navigator.hardwareConcurrency, screen.width, screen.height, innerWidth, innerHeight, devicePixelRatio].join()") ==
          "8,1920,1080,1280,720,1.25");
    CHECK(page.text("Intl.DateTimeFormat().resolvedOptions().timeZone") == "Asia/Tokyo");
    CHECK(page.text("document.hasFocus()") == "true");

    SECTION("with functions that read as native code") {
        CHECK(page.text("Function.prototype.toString.call(setTimeout)") == "function setTimeout() {\n    [native code]\n}");
        CHECK(page.text("document.createElement.toString()") == "function createElement() {\n    [native code]\n}");
        CHECK(page.text("Function.prototype.toString.toString()") == "function toString() {\n    [native code]\n}");
        CHECK(page.text("(function own() { return 1; }).toString()") == "function own() { return 1; }");
    }
    SECTION("with host scripts kept out of stacks") {
        // A listener called by the host's dispatchEvent: no host frame between.
        const auto stack = page.text("let stack; const target = document.createElement('div');"
                                     "target.addEventListener('ping', function heard() { stack = new Error('x').stack; });"
                                     "(function send() { target.dispatchEvent(new Event('ping')); })(); stack");
        CHECK_THAT(stack, ContainsSubstring("heard@https://example.test/page.js"));
        CHECK_THAT(stack, ContainsSubstring("send@https://example.test/page.js"));
        CHECK_THAT(stack, !ContainsSubstring("self-hosted"));
    }
    SECTION("with an iframe that is another realm") {
        CHECK(page.text("const frame = document.createElement('iframe'); document.body.appendChild(frame);"
                        "const inner = frame.contentWindow;"
                        "[inner !== window, inner.Object !== Object, inner.parent === window, inner.Array.isArray(new inner.Array())].join()") ==
              "true,true,true,true");
    }
}

TEST_CASE("Host tasks run as a browser orders them", "[waa][spidermonkey]") {
    Page page;
    page.text("globalThis.order = [];"
              "setTimeout(() => order.push('timeout 10'), 10);"
              "setTimeout(() => { order.push('timeout 0'); Promise.resolve().then(() => order.push('microtask in task')); }, 0);"
              "const cancelled = setTimeout(() => order.push('cancelled'), 0); clearTimeout(cancelled);"
              "Promise.resolve().then(() => order.push('microtask'));"
              "queueMicrotask(() => order.push('queued'));"
              "queueMicrotask(() => { globalThis.checkpoint = order.join(); });"
              "order.push('script');");
    // The checkpoint follows the script; the timers are tasks of their own.
    // (A later evaluation is a task too, which a due timer may precede.)
    CHECK(page.text("checkpoint") == "script,microtask,queued");
    page.idle(100ms);
    CHECK(page.text("order.join()") == "script,microtask,queued,timeout 0,microtask in task,timeout 10");
}

TEST_CASE("The host's natives back its web interfaces", "[waa][spidermonkey]") {
    Page page;
    page.text("globalThis.digest = 'pending';"
              "crypto.subtle.digest('SHA-256', new TextEncoder().encode('abc')).then(buffer => {"
              "  digest = Array.from(new Uint8Array(buffer), byte => byte.toString(16).padStart(2, '0')).join('');"
              "});");
    page.idle(50ms);
    CHECK(page.text("digest") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    CHECK(page.text("new URL('../a?b#c', 'https://example.test/x/y').href") == "https://example.test/a?b#c");
    CHECK(page.text("const url = new URL('https://example.test/'); url.pathname = '/p q'; url.href") == "https://example.test/p%20q");
    CHECK(page.text("try { new URL('nonsense'); 'parsed' } catch (error) { error.constructor.name }") == "TypeError");
    CHECK(page.text("new TextDecoder('latin1').encoding") == "windows-1252");
    CHECK(page.text("new TextDecoder().decode(new Uint8Array([0xe2, 0x82, 0xac]))") == "\xE2\x82\xAC");
    CHECK(page.text("try { new TextDecoder('utf-8', { fatal: true }).decode(new Uint8Array([0xff])); 'decoded' } catch (error) { error.constructor.name }") ==
          "TypeError");
    CHECK(page.text("crypto.randomUUID().length") == "36");
    CHECK(page.text("crypto.getRandomValues(new Uint8Array(16)).some(byte => byte !== 0)") == "true");
}

TEST_CASE("An image load goes to the caller and settles", "[waa][spidermonkey]") {
    Page page;
    page.text("globalThis.loaded = 'pending'; const image = new Image();"
              "image.onload = () => { loaded = 'load'; }; image.onerror = () => { loaded = 'error'; };"
              "image.src = 'https://example.test/generate_204?x=1';");
    page.settle();
    CHECK(page.text("loaded") == "load");
    std::lock_guard lock(page.mutex);
    CHECK(page.image_loads == std::vector<std::string>{"https://example.test/generate_204?x=1"});
}

TEST_CASE("A runtime starts the program and binds proofs to the page", "[waa][spidermonkey]") {
    auto options = options_for("PROGRAM");
    options.challenge.client_experiments_state_blob = R"([null,null,null,null,"stored",[[11,1],[22,54],[33,53],["bad",1],[44]]])";
    waa::Runtime runtime(std::move(options));
    runtime.settle();
    // The prompt is typed and Run clicked before the snapshot; a textarea
    // reads CRLF as LF.
    CHECK(runtime.run_proof("digest-1", "line one\r\nline two") == "!digest-1|line one\nline two|1");
    // The box was cleared in between; without Run nothing is clicked.
    CHECK(runtime.proof("digest-2", "second") == "!digest-2|second|1");
    CHECK(runtime.refresh_snapshot() == "!unbound||1");
}

TEST_CASE("A runtime passes the page's arguments to the program", "[waa][spidermonkey]") {
    // The snapshot reports what the initialisation function was called with.
    constexpr std::string_view reporting = R"js(
globalThis.standIn = { a(...given) {
  const [program, ready, flag, unused, callback, signals, stored, second, loggers] = given;
  const seen = JSON.stringify([given.length, program, flag, unused === undefined, typeof callback, signals, stored === undefined ? null : stored,
                               second, loggers.map(logger => typeof logger)]);
  ready(deliver => deliver(seen));
} };
)js";
    auto options = options_for("PROGRAM", reporting);
    SECTION("with the experiment signals split at key 53") {
        options.challenge.client_experiments_state_blob = R"([null,null,null,null,"stored",[[11,1],[22,54],[33,53],["bad",1],[44]]])";
        waa::Runtime runtime(std::move(options));
        CHECK(runtime.refresh_snapshot() ==
              R"([9,"PROGRAM",true,true,"function",[[11,33,22],[1,1,2]],"stored",false,["function","function","function","function"]])");
    }
    SECTION("without experiments") {
        waa::Runtime runtime(std::move(options));
        CHECK(runtime.refresh_snapshot() == R"([9,"PROGRAM",true,true,"function",[[],[]],null,false,["function","function","function","function"]])");
    }
}

TEST_CASE("A runtime reports what stops it", "[waa][spidermonkey]") {
    SECTION("an interpreter that throws") {
        const auto error = error_of([] { waa::Runtime runtime(options_for("PROGRAM", "throw new Error('interpreter refused');")); });
        CHECK_THAT(error, ContainsSubstring("502 waa_runtime_failed: Running the WAA interpreter: "));
        CHECK_THAT(error, ContainsSubstring("interpreter refused"));
    }
    SECTION("an interpreter that defines nothing") {
        CHECK(error_of([] { waa::Runtime runtime(options_for("PROGRAM", "1;")); }) ==
              "502 waa_runtime_failed: The WAA interpreter defined no global object");
    }
    SECTION("a program that hands over no snapshot function") {
        CHECK(error_of([] { waa::Runtime runtime(options_for("PROGRAM", "globalThis.standIn = { a(program, ready) { ready(null); } };")); }) ==
              "502 waa_runtime_failed: The WAA interpreter returned no snapshot function");
    }
    SECTION("a challenge without a program") {
        CHECK_THAT(error_of([] { waa::Runtime runtime(options_for("")); }), ContainsSubstring("502 waa_challenge_invalid"));
    }
    SECTION("a snapshot that throws") {
        waa::Runtime runtime(options_for("PROGRAM", "globalThis.standIn = { a(program, ready) { ready(() => { throw new Error('no snapshot today'); }); } };"));
        const auto error = error_of([&] { runtime.refresh_snapshot(); });
        CHECK_THAT(error, ContainsSubstring("502 waa_runtime_failed: Running the WAA snapshot: "));
        CHECK_THAT(error, ContainsSubstring("no snapshot today"));
        // The runtime stays usable.
        CHECK_THAT(error_of([&] { runtime.refresh_snapshot(); }), ContainsSubstring("no snapshot today"));
    }
}

TEST_CASE("A runtime gives up when its caller cancels", "[waa][spidermonkey]") {
    SECTION("a snapshot that never answers") {
        waa::Runtime runtime(options_for("silent"));
        std::stop_source source;
        std::jthread canceller([&] {
            std::this_thread::sleep_for(100ms);
            source.request_stop();
        });
        CHECK_THAT(error_of([&] { runtime.run_proof("digest", "prompt", source.get_token()); }), ContainsSubstring("499 cancelled"));
        // A later answer finds its own request.
    }
    SECTION("an interpreter that never returns") {
        std::stop_source source;
        std::jthread canceller([&] {
            std::this_thread::sleep_for(200ms);
            source.request_stop();
        });
        const auto started = std::chrono::steady_clock::now();
        CHECK_THAT(error_of([&] { waa::Runtime runtime(options_for("PROGRAM", "for (;;) {}"), source.get_token()); }),
                   ContainsSubstring("499 cancelled"));
        // Closing interrupts the script after its grace periods.
        CHECK(std::chrono::steady_clock::now() - started < 10s);
    }
}

TEST_CASE("A snapshot may answer in a later task", "[waa][spidermonkey]") {
    waa::Runtime runtime(options_for("slow"));
    CHECK(runtime.run_proof("digest", "prompt") == "!digest|prompt|1");
    CHECK(runtime.run_proof("digest", "again") == "!digest|again|2");
}

TEST_CASE("Run and Rerun are clicked with trusted mouse events", "[waa][spidermonkey]") {
    auto pointer = std::make_shared<waa::Pointer>();
    auto options = options_for("log");
    options.pointer = pointer;
    waa::Runtime runtime(std::move(options));
    // Nothing happened on the page yet; a user action activates it.
    CHECK(runtime.proof("digest", "") == "|false");
    runtime.activate();
    CHECK(runtime.proof("digest", "") == "|true");
    CHECK_FALSE(pointer->clicked());
    CHECK(runtime.run_proof("digest", "prompt") ==
          "pointerover,pointermove,mouseover,mousemove,pointerdown,mousedown,focusout,focusin,pointerup,mouseup,click|true");
    CHECK(pointer->clicked());
    // Run turned into Stop under the pointer; then Rerun on the second turn,
    // after the pointer rested on the turn.
    runtime.replaced();
    const auto started = std::chrono::steady_clock::now();
    CHECK(runtime.rerun_proof("digest", 2) ==
          "pointerover,mouseover,"
          "pointerout,pointerover,pointermove,mouseout,mouseover,mousemove,"
          "pointerout,pointerover,pointermove,mouseout,mouseover,mousemove,"
          "pointerdown,mousedown,focusout,focusin,pointerup,mouseup,click|true");
    CHECK(std::chrono::steady_clock::now() - started >= 1100ms);
    // Rerun removed the last turn under the pointer; over the conversation,
    // nothing more is replaced.
    runtime.replaced();
    CHECK(runtime.proof("digest", "") == "pointerover,mouseover|true");
    runtime.replaced();
    CHECK(runtime.proof("digest", "") == "|true");
}

TEST_CASE("A runtime keeps what the page's BotGuard wrapper records", "[waa][spidermonkey]") {
    const auto text = [](const std::vector<waa::Metric> &metrics) {
        std::vector<std::string> lines;
        for (const auto &metric : metrics) lines.push_back(metric.metric + " " + metric.label + " " + std::to_string(static_cast<long long>(metric.value)));
        return lines;
    };
    waa::Runtime runtime(options_for("metrics"));
    auto taken = text(runtime.take_metrics());
    // The initialisation is counted and timed until the snapshot function
    // arrives; the time varies.
    REQUIRE(taken.size() == 8);
    CHECK(taken[7].starts_with("el t "));
    taken.pop_back();
    CHECK(taken == std::vector<std::string>{"ec t 1", "ec h 1", "el h 5", "el x 7", "cec 3 1", "od/p  9", "od/n n 2"});
    CHECK(runtime.take_metrics().empty());
    // A snapshot is counted, timed and measured.
    const auto snapshot = runtime.refresh_snapshot();
    taken = text(runtime.take_metrics());
    REQUIRE(taken.size() == 3);
    CHECK(taken[0] == "ec n 1");
    CHECK(taken[1].starts_with("el n "));
    CHECK(taken[2] == "frs  " + std::to_string(snapshot.size()));
}

TEST_CASE("The embedded host files are identified for diagnostics", "[waa][spidermonkey]") {
    const auto versions = waa::host_versions();
    for (const std::string_view name : {"dom", "host", "shape"}) {
        REQUIRE(versions.contains(name));
        CHECK(versions.at(name).as_string().size() == 64);
    }
    CHECK(versions.at("spidermonkey").as_string() == "158.0.1");
}

TEST_CASE("Reentrant native registration and multiple iframes never invalidate callbacks", "[waa][spidermonkey]") {
    Engine engine;
    engine.run([&] {
        auto &context = *engine.context;
        std::string captured = "kept-state";
        const auto expand = context.new_function(engine.global, "expand", 1, [&context, global = engine.global, captured](js::Call &call) {
            const auto arg = call.arg_string(0);
            for (int index = 0; index < 64; ++index) {
                const auto extra = context.new_function(global, "extra", 0, [index](js::Call &nested) {
                    nested.set_return(js::Value::of(static_cast<double>(index)));
                });
                context.release(extra);
            }
            call.set_return(js::Value::of(captured + ":" + arg));
        });
        context.set(engine.global, "expand", js::Value::object(expand));
        context.release(expand);
    });
    CHECK(engine.text("expand('ok')") == "kept-state:ok");

    Page page;
    CHECK(page.text("(() => {"
                    "  const results = [];"
                    "  for (let i = 0; i < 16; ++i) {"
                    "    const frame = document.createElement('iframe');"
                    "    document.body.appendChild(frame);"
                    "    results.push(frame.contentWindow.crypto.randomUUID().length);"
                    "  }"
                    "  return results.every(n => n === 36) + ':' + results.length;"
                    "})()") == "true:16");
}

TEST_CASE("Host timers, rejections and loaders handle edge cases cleanly", "[waa][spidermonkey]") {
    Page page;
    page.text("globalThis.timers = [];"
              "setTimeout(() => timers.push('nan'), NaN);"
              "setTimeout(() => timers.push('inf'), Infinity);"
              "setTimeout(() => timers.push('ninf'), -Infinity);"
              "setTimeout(() => timers.push('neg'), -25);"
              "setTimeout(() => timers.push('huge'), 1e30);"
              "globalThis.microtaskAfterReject = 'pending';"
              "Promise.reject(new Error('unhandled'));"
              "Promise.resolve().then(() => { globalThis.microtaskAfterReject = 'done'; });");
    page.idle(25ms);
    CHECK(page.text("timers.join()") == "nan,inf,ninf,neg");
    CHECK(page.text("microtaskAfterReject") == "done");

    for (int index = 0; index < 6; ++index) {
        page.text("(() => { const img = new Image(); img.src = 'https://example.test/p.png?i=" + std::to_string(index) + "'; })()");
        page.settle();
    }
    std::lock_guard lock(page.mutex);
    CHECK(page.image_loads.size() == 6);
}

TEST_CASE("Rerun proofs serialize safely with concurrent callers", "[waa][spidermonkey]") {
    auto pointer = std::make_shared<waa::Pointer>();
    auto options = options_for("log");
    options.pointer = pointer;
    waa::Runtime runtime(std::move(options));
    CHECK_THAT(runtime.run_proof("digest-0", "first"), ContainsSubstring("click|true"));
    CHECK_THAT(runtime.rerun_proof("digest-r", 3), ContainsSubstring("click|true"));
    CHECK(pointer->step({0ms, waa::PointerStep::Action::move, "rerun"}).rounds == 3);
    auto first = std::async(std::launch::async, [&] { return runtime.rerun_proof("digest-1", 2); });
    auto second = std::async(std::launch::async, [&] { return runtime.rerun_proof("digest-2", 4); });
    CHECK_THAT(first.get(), ContainsSubstring("click|true"));
    CHECK_THAT(second.get(), ContainsSubstring("click|true"));
    const int final_rounds = pointer->step({0ms, waa::PointerStep::Action::move, "rerun"}).rounds;
    CHECK((final_rounds == 2 || final_rounds == 4));
}

TEST_CASE("Host caps concurrent image loaders at 16 and reaps completed threads", "[waa][spidermonkey][security]") {
    Thread host;
    std::unique_ptr<waa::Agent> agent;
    std::mutex mu;
    std::condition_variable cv;
    bool release = false;
    std::atomic<int> active{0};
    std::atomic<int> peak{0};
    std::atomic<int> started{0};

    host.run([&] {
        const auto load_image = [&](std::string_view, std::stop_token stop) {
            const int cur = active.fetch_add(1) + 1;
            int prev = peak.load();
            while (cur > prev && !peak.compare_exchange_weak(prev, cur)) {}
            started.fetch_add(1);
            {
                std::unique_lock lock(mu);
                while (!release && !stop.stop_requested()) cv.wait_for(lock, 10ms);
            }
            active.fetch_sub(1);
            return !stop.stop_requested();
        };
        agent = std::make_unique<waa::Agent>(host.loop, page_profile(), load_image, nullptr, host.loop.closed());
        host.loop.cleanup = [&] { agent->close(); };
        host.loop.after_task = [&] { agent->after_task(); };
        agent->top = &agent->install_realm("top", 0);
    });
    struct Cleanup {
        Thread &h;
        std::unique_ptr<waa::Agent> &a;
        std::mutex &m;
        std::condition_variable &c;
        bool &rel;
        ~Cleanup() {
            {
                std::lock_guard lock(m);
                rel = true;
            }
            c.notify_all();
            h.loop.join();
            a.reset();
        }
    } cleanup{host, agent, mu, cv, release};

    auto eval_text = [&](std::string_view src) {
        return host.run([&] {
            const auto v = agent->evaluate(agent->top->global, src, "https://example.test/cap.js");
            agent->context().release(v);
            return text_of(v);
        });
    };

    // Launch 24 simultaneous image loads: at most 16 run concurrently, 8 immediately fail.
    eval_text("globalThis.okCount = 0; globalThis.errCount = 0;"
              "for (let i = 0; i < 24; ++i) {"
              "  const img = new Image();"
              "  img.onload = () => { globalThis.okCount++; };"
              "  img.onerror = () => { globalThis.errCount++; };"
              "  img.src = 'https://example.test/cap.png?i=' + i;"
              "}");

    for (const auto deadline = Clock::now() + 5s; Clock::now() < deadline;) {
        if (started.load() == 16 && eval_text("String(globalThis.errCount)") == "8") break;
        std::this_thread::sleep_for(10ms);
    }
    CHECK(peak.load() <= 16);
    CHECK(started.load() == 16);
    CHECK(eval_text("String(globalThis.errCount)") == "8");

    {
        std::lock_guard lock(mu);
        release = true;
    }
    cv.notify_all();

    std::promise<void> settled;
    host.loop.post([&] { agent->when_settled([&] { settled.set_value(); }); });
    REQUIRE(settled.get_future().wait_for(10s) == std::future_status::ready);
    CHECK(eval_text("String(globalThis.okCount)") == "16");

    // Reaped slots allow new loads after the previous 16 complete.
    eval_text("const extra = new Image();"
              "extra.onload = () => { globalThis.okCount++; };"
              "extra.src = 'https://example.test/after.png';");
    std::promise<void> settled2;
    host.loop.post([&] { agent->when_settled([&] { settled2.set_value(); }); });
    REQUIRE(settled2.get_future().wait_for(10s) == std::future_status::ready);
    CHECK(eval_text("String(globalThis.okCount)") == "17");
}
#endif
