// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// The experimental SpiderMonkey backend: the AI Studio page without a
// browser. The page's requests go out over libcurl and Google's WAA program
// runs in the embedded engine. After AIStudio2API's
// internal/aistudio/runtime_go.go (MIT).
#include "ais2api/spidermonkey.hpp"
#include "../browser/firefox_http.hpp"
#include "../browser/generation.hpp"
#include "../browser/google_auth.hpp"
#include "../browser/rpc_error.hpp"
#include "ais2api/browser.hpp"
#include "ais2api/camoufox.hpp"
#include "ais2api/console.hpp"
#include "ais2api/firefox_identity.hpp"
#include "ais2api/proxy_pool.hpp"
#include "ais2api/region.hpp"
#include "ais2api/runtime.hpp"
#include "ais2api/store.hpp"
#include <algorithm>
#include <atomic>
#include <cctype>
#include <condition_variable>
#include <map>
#include <mutex>
#include <thread>
#include <tuple>

namespace ais2api {
namespace {
using namespace std::chrono_literals;
namespace sm = spidermonkey_detail;
using browser_detail::HttpRequest;
using browser_detail::HttpSession;

constexpr std::string_view origin = "https://aistudio.google.com";
constexpr std::string_view maker_suite =
    "https://alkalimakersuite-pa.clients6.google.com/$rpc/google.internal.alkali.applications.makersuite.v1.MakerSuiteService/";
constexpr std::string_view waa_create_url = "https://waa-pa.clients6.google.com/$rpc/google.internal.waa.v1.Waa/Create";
// What the page's Waa/Create carries: its request key, and the WAA service's
// own API key in place of the page's.
constexpr std::string_view waa_request_key = "lmnUSbltwc5ULv48iKLX";
constexpr std::string_view waa_api_key = "AIzaSyBGb5fGAyC-pRcRU6MUHb__b_vKha71HRE";
// A page renews its WAA program after this long.
constexpr auto vm_lifetime = 12h;
// The page counts its prompt box's tokens this long after Run.
constexpr auto count_tokens_delay = 2200ms;
// The Firefox the backend claims: the version of its SpiderMonkey and of the
// shape table the host follows.
constexpr std::string_view claimed_firefox = "158";
constexpr std::string_view generated_firefox_version = "158.0";
// Firefox follows at most this many redirects in a row.
constexpr int redirect_limit = 20;

[[noreturn]] void incompatible(std::string message) { throw Error(502, "browser_incompatible", std::move(message)); }

std::string query_escape(std::string_view text) {
    constexpr char hex[] = "0123456789ABCDEF";
    std::string out;
    for (const unsigned char c : text) {
        if (std::isalnum(c) || c == '-' || c == '_' || c == '.' || c == '~') out += static_cast<char>(c);
        else {
            out += '%';
            out += hex[c >> 4];
            out += hex[c & 15];
        }
    }
    return out;
}
std::string host_of(std::string_view url) {
    const auto scheme = url.find("://");
    auto rest = scheme == std::string_view::npos ? url : url.substr(scheme + 3);
    auto authority = rest.substr(0, rest.find_first_of("/?#"));
    if (const auto at = authority.rfind('@'); at != std::string_view::npos) authority.remove_prefix(at + 1);
    if (!authority.empty() && authority.front() == '[') {
        const auto close = authority.find(']');
        if (close == std::string_view::npos) return {};
        if (close + 1 < authority.size() && authority[close + 1] != ':') return {};
        authority = authority.substr(0, close + 1);
    } else if (const auto port = authority.rfind(':'); port != std::string_view::npos) {
        authority = authority.substr(0, port);
    }
    std::string host(authority);
    for (auto &c : host) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return host;
}
std::vector<std::string> header_values(const browser_detail::HttpHeaders &headers, std::string_view name) {
    std::vector<std::string> values;
    for (const auto &[key, value] : headers)
        if (key.size() == name.size() && std::equal(key.begin(), key.end(), name.begin(), [](char a, char b) {
                return std::tolower(static_cast<unsigned char>(a)) == std::tolower(static_cast<unsigned char>(b));
            }))
            values.push_back(value);
    return values;
}
unsigned retry_after(const browser_detail::HttpHeaders &headers) {
    return browser_detail::parse_retry_after_header(browser_detail::header_value(headers, "retry-after"));
}
std::chrono::milliseconds whole_milliseconds(std::chrono::microseconds duration) {
    return std::chrono::duration_cast<std::chrono::milliseconds>(duration);
}
// Waits until `moment`; 499 when the token is requested first.
void wait_until(std::chrono::system_clock::time_point moment, std::stop_token token) {
    const auto left = moment - std::chrono::system_clock::now();
    if (left > std::chrono::system_clock::duration::zero()) {
        std::mutex mutex;
        std::condition_variable_any wake;
        std::unique_lock lock(mutex);
        wake.wait_for(lock, token, left, [] { return false; });
    }
    check_cancel(token);
}
// The interpreter's name in the cache directory: its digest, which Waa/Create
// sends as unpadded URL-safe Base64.
bool cacheable_hash(std::string_view hash) {
    return !hash.empty() && hash.size() <= 128 &&
           std::all_of(hash.begin(), hash.end(), [](unsigned char c) { return std::isalnum(c) || c == '-' || c == '_'; });
}
// Combines a caller cancellation token with an operation timeout so WAA calls
// distinguish caller cancellation (499 cancelled) from timeout (504 waa_timeout).
class DeadlineToken {
  public:
    DeadlineToken(std::stop_token parent, std::chrono::milliseconds timeout)
        : deadline_(Clock::now() + timeout), callback_(parent, ForwardStop{source_}) {
        if (parent.stop_requested()) source_.request_stop();
        if (!source_.stop_requested()) {
            watcher_ = std::jthread([this](std::stop_token done) {
                std::unique_lock lock(mutex_);
                const bool expired = !cv_.wait_until(lock, done, deadline_, [&] { return finished_; }) && !done.stop_requested();
                lock.unlock();
                if (expired) {
                    timed_out_.store(true, std::memory_order_release);
                    source_.request_stop();
                }
            });
        }
    }
    ~DeadlineToken() {
        {
            std::lock_guard lock(mutex_);
            finished_ = true;
        }
        cv_.notify_all();
        if (watcher_.joinable()) {
            watcher_.request_stop();
            watcher_.join();
        }
    }
    DeadlineToken(const DeadlineToken &) = delete;
    DeadlineToken &operator=(const DeadlineToken &) = delete;

    std::stop_token token() const noexcept { return source_.get_token(); }
    bool timed_out() const noexcept { return timed_out_.load(std::memory_order_acquire); }

  private:
    struct ForwardStop {
        std::stop_source &target;
        void operator()() const noexcept { target.request_stop(); }
    };
    Clock::time_point deadline_;
    std::mutex mutex_;
    std::condition_variable_any cv_;
    bool finished_ = false;
    std::atomic<bool> timed_out_{false};
    std::stop_source source_;
    std::stop_callback<ForwardStop> callback_;
    std::jthread watcher_;
};
std::string safe_redirect_target(std::string_view url) {
    auto trimmed = url.substr(0, url.find_first_of("?#"));
    if (const auto scheme = trimmed.find("://"); scheme != std::string_view::npos)
        trimmed.remove_prefix(scheme + 3);
    if (const auto slash = trimmed.find('/'); slash != std::string_view::npos) {
        const auto authority = trimmed.substr(0, slash);
        if (const auto at = authority.rfind('@'); at != std::string_view::npos)
            return std::string(authority.substr(at + 1)) + std::string(trimmed.substr(slash));
    } else if (const auto at = trimmed.rfind('@'); at != std::string_view::npos) {
        trimmed.remove_prefix(at + 1);
    }
    return std::string(trimmed);
}
} // namespace

namespace spidermonkey_detail {
std::string run_vm_refresh_snapshot(std::stop_token parent, std::chrono::milliseconds timeout,
                                    std::string_view account_id,
                                    const std::function<std::string(std::stop_token)> &fetch,
                                    const std::function<void()> &reset_vm,
                                    const std::function<void(json::object)> &emit_log) {
    DeadlineToken deadline(parent, timeout);
    try {
        return fetch(deadline.token());
    } catch (const Error &error) {
        if (error.code == "cancelled") {
            reset_vm();
            check_cancel(parent);
            if (deadline.timed_out()) {
                json::object record{{"event", "spidermonkey_vm_refresh_timeout"},
                                    {"account_id", std::string(account_id)}};
                if (emit_log) emit_log(std::move(record));
                else console::emit_record(record);
                return "E:UCE";
            }
            throw;
        }
        return "E:UCE";
    }
}
std::string run_vm_refresh_snapshot(std::stop_token parent, std::chrono::milliseconds timeout,
                                    std::string_view account_id,
                                    const std::function<std::string(std::stop_token)> &fetch,
                                    const std::function<void()> &reset_vm) {
    return run_vm_refresh_snapshot(std::move(parent), timeout, account_id, fetch, reset_vm, {});
}
} // namespace spidermonkey_detail

struct SpiderMonkeyGateway::Impl {
    Config config;
    Store &store;
    ProxyPool *proxy_pool = nullptr;
    std::mutex mutex;
    std::mutex log_sink_mutex;
    GenerationBackend::LogSink log_sink;
    void emit_log(json::object record) {
        GenerationBackend::LogSink sink;
        {
            std::lock_guard lock(log_sink_mutex);
            sink = log_sink;
        }
        if (sink) sink(std::move(record));
        else console::emit_record(record);
    }
    std::string phase = "idle", last_status = "idle", cookie_refresh = "not_attempted";

    // The resident account: its cookies and connections, and the identity the
    // page's requests and host show.
    struct SessionIdentity {
        std::shared_ptr<const firefox_identity::Identity> identity;
        std::string digest;
        unsigned seed = 0;
        std::string timezone, locale;
        std::string proxy_url;
        bool operator==(const SessionIdentity &other) const {
            return digest == other.digest && seed == other.seed && timezone == other.timezone &&
                   locale == other.locale && proxy_url == other.proxy_url;
        }
    };
    struct StoredIdentity {
        std::string account;
        unsigned seed = 0;
        std::shared_ptr<const firefox_identity::Identity> identity;
        std::string digest;
    };
    std::string account_id, account_fingerprint, auth_user = "0", adopted_page_id;
    std::string active_proxy_id, active_proxy_url;
    bool active_proxy_from_pool = false;
    std::optional<SessionIdentity> active_identity;
    std::optional<StoredIdentity> stored_identity;
    json::object session_state;
    json::array base_template;
    std::unique_ptr<HttpSession> http;
    sm::HostIdentity host;
    sm::PageHeaders headers;
    std::string platform;
    browser_detail::GoogleAuthorizationCache authorization_cache;
    Clock::time_point cookies_saved_at{};
    bool cookies_dirty = false;

    // What loading the page gave.
    struct Page {
        std::string url, api_key, visit_id, extension, email;
        json::object globals;
        bool trusted_types = false;
        std::chrono::system_clock::time_point navigation_start, loaded;
        // The page's PerformanceNavigationTiming and the legacy domLoading.
        json::object navigation;
        int dom_loading = 0;
        // Where the trusted pointer and the focus are, for the page's
        // programs in turn.
        std::shared_ptr<waa::Pointer> pointer = std::make_shared<waa::Pointer>();
    };
    std::optional<Page> page;
    std::string tier = "unknown";
    Clock::time_point tier_expires{}, tier_retry{};
    bool models_discovered = false;

    // The page's WAA program.
    std::unique_ptr<waa::Runtime> vm;
    Clock::time_point vm_started{};
    std::string interpreter_hash;
    unsigned vms_started = 0;

    // The program whose click on Run or Rerun the next GenerateContent
    // answers, and that response while its body is open: the page replaces
    // the element under the pointer when the response starts and ends.
    waa::Runtime *running = nullptr, *answering = nullptr;
    // The conversations each account's page ran, to run one again as Rerun.
    sm::PageRuns page_runs;
    std::mt19937_64 random{std::random_device{}()};

    // The CountTokens the page sends after Run.
    std::jthread follow_up;

    Impl(const Config &c, Store &s, ProxyPool *pool) : config(c), store(s), proxy_pool(pool) {}
    ~Impl() { close(); }

    ProxyTarget resolve_proxy(const Account &account) {
        if (proxy_pool) {
            auto target = proxy_pool->resolve_for_account(account.id, store);
            if (!target.available)
                throw Error(503, "proxy_pool_exhausted",
                            "No healthy proxy is available for this account (" + target.unavailable_reason + ")");
            return target;
        }
        return ProxyTarget{"global", config.proxy, config.browser_proxy_relay, false, true, false, {}};
    }
    void note_proxy_success() const {
        if (proxy_pool && active_proxy_from_pool && !active_proxy_id.empty())
            proxy_pool->record_success(active_proxy_id, 0, false, active_proxy_url);
    }
    void note_proxy_failure(const Error &error) const {
        if (!proxy_pool || !active_proxy_from_pool || active_proxy_id.empty()) return;
        if (error.code == "proxy_failed" || error.code == "proxy_auth_unsupported") {
            proxy_pool->record_failure(active_proxy_id,
                                       error.network_detail.empty() ? std::string_view(error.code)
                                                                    : std::string_view(error.network_detail),
                                       0, false, active_proxy_url);
        } else if (error.code == "upstream_timeout" && error.network_detail == "proxy_timeout") {
            proxy_pool->record_failure(active_proxy_id, "proxy_timeout", 0, false, active_proxy_url);
        }
    }
    browser_detail::HttpResponse send_http(HttpRequest request, std::stop_token token,
                                           std::chrono::milliseconds timeout, std::size_t max_bytes) {
        try {
            auto response = http->send(std::move(request), token, timeout, max_bytes);
            if (response.status > 0) note_proxy_success();
            return response;
        } catch (const Error &error) {
            note_proxy_failure(error);
            throw;
        }
    }

    void drop_page() noexcept {
        running = answering = nullptr;
        pending_experiment.reset();
        page_runs = {};
        base_template.clear();
        adopted_page_id.clear();
        // The program's loads use the session: they end before it does.
        vm.reset();
        page.reset();
        authorization_cache.clear();
        tier = "unknown";
        tier_expires = tier_retry = {};
        models_discovered = false;
    }
    void close() noexcept {
        if (follow_up.joinable()) {
            follow_up.request_stop();
            follow_up.join();
        }
        drop_page();
        http.reset();
        cookies_dirty = false;
        active_identity.reset();
        active_proxy_id.clear();
        active_proxy_url.clear();
        active_proxy_from_pool = false;
        account_id.clear();
        account_fingerprint.clear();
        session_state = {};
        last_status = "closed";
        phase = "idle";
    }

    static std::string fingerprint_of(const Account &account) {
        return sha256(json::serialize(account.storage_state) + "\n" + account.auth_user + "\n" + account.email);
    }

    json::object identity_summary(const firefox_identity::Identity &identity) const {
        return {{"platform", firefox_identity::os_name(identity.os)},
                {"userAgent", headers.user_agent},
                {"claimsHostGpu", identity.claims_host_gpu},
                {"canvasCovered", identity.canvas_covered},
                {"hostGpu", "not_checked"},
                {"model", identity.model},
                {"catalog", identity.catalog.substr(0, 12)},
                {"generatedFor", identity.browser}};
    }

    // The account's identity: the stored one, or one generated for it now
    // without launching a browser and stored with its seed. An account being
    // imported is not stored yet; its identity is generated from the seed the
    // store will assign it, so its first stored request draws the same one.
    SessionIdentity identity_for(const Account &account) {
        BrowserFingerprint fingerprint;
        bool stored = true;
        try {
            fingerprint = store.fingerprint(account.id);
        } catch (const Error &error) {
            if (error.code != "account_not_found") throw;
            fingerprint.seed = default_fingerprint_seed(account.id);
            stored = false;
        }
        SessionIdentity result{nullptr, {}, fingerprint.seed,
                               fingerprint.timezone.empty() ? host_timezone() : fingerprint.timezone,
                               fingerprint.locale.empty() ? host_locale() : fingerprint.locale};
        if (stored && stored_identity && stored_identity->account == account.id && stored_identity->seed == fingerprint.seed) {
            result.identity = stored_identity->identity;
            result.digest = stored_identity->digest;
            return result;
        }
        auto saved = stored ? store.firefox_identity(account.id) : std::nullopt;
        if (!saved) {
            FpgenModelPin pin;
            try {
                pin = fpgen_model_pin();
            } catch (const Error &error) {
                throw Error(503, "browser_not_configured", std::string("The fpgen model is not pinned: ") + error.what());
            }
            const auto model = load_fpgen_model(config.data_dir, pin);
            auto machine = firefox_identity::local_host();
            machine.gpu = std::nullopt;
            const auto generated = firefox_identity::generate(
                model, pin.tag, machine,
                browser_detail::identity_salt(store.identity_secret(), account.id, fingerprint.seed),
                generated_firefox_version);
            saved = firefox_identity::to_json(generated);
            (*saved)["seed"] = fingerprint.seed;
            if (stored) store.save_firefox_identity(account.id, *saved);
            emit_log({{"event", "spidermonkey_identity"},
                      {"account_id", account.id},
                      {"stored", stored},
                      {"claims_host_gpu", generated.claims_host_gpu},
                      {"canvas_covered", generated.canvas_covered}});
        }
        auto identity = std::make_shared<const firefox_identity::Identity>(firefox_identity::from_json(*saved));
        result.identity = identity;
        result.digest = sha256(json::serialize(*saved));
        if (stored) stored_identity = StoredIdentity{account.id, fingerprint.seed, identity, result.digest};
        return result;
    }

    // The account's cookies, identity and connections, kept while the account
    // and its stored state stay the same.
    void ensure_session(const Account &account) {
        if (account.auth_user.empty() || account.auth_user.size() > 3 ||
            !std::all_of(account.auth_user.begin(), account.auth_user.end(), [](unsigned char c) { return std::isdigit(c); }))
            throw Error(400, "invalid_auth_user", "auth_user must be a nonnegative integer");
        const auto *cookies = account.storage_state.if_contains("cookies");
        if (!cookies || !cookies->is_array() || cookies->as_array().empty())
            throw Error(401, "missing_cookies", "Account has no storage-state cookies");
        const auto target = resolve_proxy(account);
        auto next_identity = identity_for(account);
        next_identity.proxy_url = target.url;
        if (http && adopted_page_id.empty() && account.id == account_id && fingerprint_of(account) == account_fingerprint &&
            active_identity == next_identity) {
            active_proxy_id = target.proxy_id;
            active_proxy_url = target.url;
            active_proxy_from_pool = target.from_pool;
            return;
        }
        close();
        phase = "session";
        const auto &identity = *next_identity.identity;
        auto config_values = identity.config;
        if (auto *user_agent = config_values.if_contains("navigator.userAgent"); user_agent && user_agent->is_string())
            *user_agent = firefox_identity::detail::rewrite_version(user_agent->as_string(), claimed_firefox);
        firefox_identity::detail::apply_locale(config_values, next_identity.locale, next_identity.timezone);
        host = sm::host_identity(config_values);
        if (host.user_agent.empty()) incompatible("The account's Firefox identity has no user agent");
        headers = {host.user_agent, host.accept_language, HttpSession::accept_encoding()};
        platform = std::string(firefox_identity::os_name(identity.os));
        HttpSession::Options options;
        options.proxy = target.url;
        options.cookies = browser_detail::injected_cookies(cookies->as_array());
        http = std::make_unique<HttpSession>(std::move(options));
        active_identity = std::move(next_identity);
        active_proxy_id = target.proxy_id;
        active_proxy_url = target.url;
        active_proxy_from_pool = target.from_pool;
        account_id = account.id;
        account_fingerprint = fingerprint_of(account);
        auth_user = std::to_string(std::stoul(account.auth_user));
        session_state = account.storage_state;
        cookies_saved_at = Clock::now();
        last_status = "session_ready";
    }

    // Reuses a live Camoufox page's UA, cookies, template and RPC context for
    // the hybrid transport experiment cell.
    void adopt_experiment_page(const Account &account, const json::object &session) {
        if (account.auth_user.empty() || account.auth_user.size() > 3 ||
            !std::all_of(account.auth_user.begin(), account.auth_user.end(), [](unsigned char c) { return std::isdigit(c); }))
            throw Error(400, "invalid_auth_user", "auth_user must be a nonnegative integer");
        const auto *cookies = session.if_contains("cookies");
        if (!cookies || !cookies->is_array() || cookies->as_array().empty())
            throw Error(401, "missing_cookies", "Camoufox page session has no cookies");
        const auto *context = session.if_contains("context");
        if (!context || !context->is_object())
            incompatible("Camoufox page session has no captured template context");
        const auto &ctx = context->as_object();
        const auto api_key = string_or(ctx, "apiKey");
        if (api_key.empty()) incompatible("Camoufox page session has no API key");
        const auto user_agent = string_or(session, "userAgent");
        if (user_agent.empty()) incompatible("Camoufox page session has no user agent");
        const auto page_id = string_or(session, "pageId");
        const auto next_page_id = page_id.empty() ? std::string("camoufox") : page_id;
        const auto target = resolve_proxy(account);
        const auto next_fingerprint =
            sha256(json::serialize(*cookies) + "\n" + account.auth_user + "\n" + next_page_id + "\n" + target.url);
        if (!http || adopted_page_id != next_page_id || account_id != account.id || account_fingerprint != next_fingerprint) {
            close();
            HttpSession::Options options;
            options.proxy = target.url;
            options.cookies = cookies->as_array();
            http = std::make_unique<HttpSession>(std::move(options));
            account_id = account.id;
            account_fingerprint = next_fingerprint;
            adopted_page_id = next_page_id;
            auth_user = std::to_string(std::stoul(account.auth_user));
            cookies_saved_at = Clock::now();
        }
        active_proxy_id = target.proxy_id;
        active_proxy_url = target.url;
        active_proxy_from_pool = target.from_pool;
        auto accept_language = string_or(session, "acceptLanguage");
        if (accept_language.empty()) accept_language = "en-US,en;q=0.5";
        headers = {user_agent, std::move(accept_language), HttpSession::accept_encoding()};
        platform = string_or(session, "platform");
        host = {};
        host.user_agent = user_agent;
        host.accept_language = headers.accept_language;
        host.profile.timezone = string_or(ctx, "timezone", "UTC");
        if (const auto *body = ctx.if_contains("body"); body && body->is_array()) base_template = body->as_array();
        else base_template.clear();
        Page adopted;
        adopted.url = string_or(ctx, "url");
        adopted.api_key = api_key;
        adopted.visit_id = string_or(ctx, "visitId");
        adopted.extension = string_or(ctx, "extension");
        page = std::move(adopted);
        const auto captured_tier = string_or(ctx, "tier", "unknown");
        if (captured_tier != "unknown") {
            tier = captured_tier;
            tier_expires = Clock::now() + 10min;
            tier_retry = {};
        }
        last_status = "page_ready";
        phase = "ready";
    }

    std::string authorization() {
        auto value = authorization_cache.authorization(
            [&] { return http ? browser_detail::cookies_for_host(http->cookies(), "aistudio.google.com") : json::array{}; });
        if (value.empty()) throw Error(401, "missing_cookies", "The account's cookies cannot sign requests");
        return value;
    }
    sm::RpcContext rpc_context(bool page_context) {
        sm::RpcContext rpc;
        rpc.api_key = page ? page->api_key : std::string();
        rpc.auth_user = auth_user;
        rpc.authorization = authorization();
        if (page_context && page) {
            rpc.visit_id = page->visit_id;
            rpc.extension = page->extension;
        }
        return rpc;
    }
    browser_detail::HttpResponse rpc(std::string_view method, std::string body, const sm::RpcContext &context, std::stop_token token,
                                     std::chrono::milliseconds timeout = 30s) {
        HttpRequest request{"POST", std::string(maker_suite) + std::string(method), sm::rpc_headers(headers, context), std::move(body)};
        return send_http(std::move(request), token, timeout, 16 << 20);
    }

    // The page, loaded as the address bar loads it, then the RPCs its
    // application needs before anything else: the logging context, whose
    // fields become a header of later requests, and the benefit tier.
    void ensure_page(const Account &account, std::string_view model, std::stop_token token) {
        ensure_session(account);
        if (page) return;
        phase = "page_load";
        Page loaded;
        auto target = std::string(origin) + (auth_user == "0" ? "" : "/u/" + auth_user) + "/prompts/new_chat?" +
                      (model.empty() ? std::string() : "model=" + query_escape(model) + "&") + "temporary=true";
        loaded.navigation_start = std::chrono::system_clock::now();
        browser_detail::HttpResponse response;
        // A browser follows Google's sign-in check through accounts.google.com,
        // which refreshes the session's cookies and comes back; only a chain
        // that ends there is a sign-in.
        for (int redirect = 0;; ++redirect) {
            if (redirect > 10) incompatible("AI Studio redirected the page too often");
            // Firefox gives the top-level document its highest weight.
            response = send_http({"GET", target, sm::document_headers(headers), std::nullopt, 42, true}, token, 60s, 16 << 20);
            if (response.status < 300 || response.status >= 400) break;
            const auto next = sm::resolve_location(target, browser_detail::header_value(response.headers, "location"));
            if (next.empty()) incompatible("AI Studio redirected the page nowhere");
            // Host and path only: never log query strings or credentials.
            emit_log({{"event", "spidermonkey_redirect"}, {"status", response.status},
                      {"to", safe_redirect_target(next)}});
            target = next;
        }
        if (host_of(target) == "accounts.google.com") throw Error(401, "session_expired", "Google redirected the account to sign-in");
        if (target.find("/available-regions") != std::string::npos)
            throw Error(403, "region_blocked", "AI Studio is unavailable in the account's region");
        if (response.status != 200)
            throw Error(502, "upstream_error", "The AI Studio page returned HTTP " + std::to_string(response.status));
        loaded.loaded = std::chrono::system_clock::now();
        const auto since_start = [&](std::chrono::system_clock::time_point moment) {
            return std::chrono::duration_cast<std::chrono::milliseconds>(moment - loaded.navigation_start);
        };
        const auto &timing = response.timing;
        sm::PageLoad load{.url = target,
                          .protocol = response.protocol,
                          .new_connection = timing.new_connection,
                          .lookup = whole_milliseconds(timing.resolved),
                          .connect = whole_milliseconds(timing.connected - timing.resolved),
                          .tunnel = timing.tunneled > timing.connected ? whole_milliseconds(timing.tunneled - timing.connected)
                                                                       : std::chrono::milliseconds(0),
                          .end = since_start(loaded.loaded),
                          .decoded = response.body.size()};
        std::tie(loaded.navigation, loaded.dom_loading) = sm::navigation_timing(load, random);
        // The page's subresources are not loaded here: the document's parsing
        // follows from the body's end.
        sm::document_timing(loaded.navigation, load.end, random);
        loaded.url = target;
        loaded.api_key = sm::page_api_key(response.body);
        if (loaded.api_key.empty()) incompatible("The AI Studio page carries no API key");
        loaded.globals = sm::page_globals(response.body);
        loaded.trusted_types = sm::requires_trusted_types(header_values(response.headers, "content-security-policy"));
        loaded.email = sm::page_email(response.body);
        const auto lower = [](std::string text) {
            for (auto &c : text) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
            return text;
        };
        if (!loaded.email.empty() && !account.email.empty() && lower(loaded.email) != lower(account.email))
            throw Error(401, "identity_mismatch", "The verified Google account differs from the selected account");
        std::string().swap(response.body);
        loaded.visit_id = sm::new_visit_id();
        page = std::move(loaded);

        phase = "logging_context";
        try {
            auto context = rpc_context(false);
            context.visit_id = page->visit_id;
            const auto logging = rpc("GetLoggingContext", "[]", context, token);
            if (auto failure = sm::page_rpc_failure("GetLoggingContext", logging.status, logging.body)) throw *failure;
            if (const auto fields = sm::encode_jspb_fields(logging.body); !fields.empty()) page->extension = ais2api::base64_encode(fields);
            refresh_tier(token, true);
        } catch (...) {
            page.reset();
            throw;
        }
        last_status = "page_ready";
        phase = "ready";
    }

    // The benefit tier, as the page reads it: kept ten minutes, asked again
    // after 30 s when the answer was not one.
    void refresh_tier(std::stop_token token, bool force = false) {
        const auto now = Clock::now();
        if (!force && (now < tier_expires || now < tier_retry)) return;
        try {
            const auto response = rpc("GetAiStudioBenefitTier", "[]", rpc_context(true), token, 15s);
            const auto read = response.status == 200 ? sm::benefit_tier(response.body) : std::string("unknown");
            tier = read;
            if (read == "unknown") {
                tier_expires = {};
                tier_retry = now + 30s;
            } else {
                tier_expires = now + 10min;
                tier_retry = {};
            }
        } catch (const Error &error) {
            if (error.code == "cancelled") throw;
            tier = "unknown";
            tier_expires = {};
            tier_retry = now + 30s;
        }
    }
    std::string fresh_tier() const { return Clock::now() < tier_expires ? tier : std::string("unknown"); }

    waa::Challenge create_challenge(std::vector<std::string> refresh, std::stop_token token) {
        json::array body{waa_request_key};
        for (auto &item : refresh) body.emplace_back(std::move(item));
        auto context = rpc_context(false);
        context.api_key = std::string(waa_api_key);
        HttpRequest request{"POST", std::string(waa_create_url), sm::waa_headers(headers, context), json::serialize(body)};
        const auto response = send_http(std::move(request), token, 30s, 8 << 20);
        if (auto failure = sm::page_rpc_failure("Waa/Create", response.status, response.body)) throw *failure;
        return waa::parse_challenge(response.body);
    }

    // The interpreter a challenge names: inline, cached by its digest, or
    // fetched as the page's <script> fetches it. Its digest is checked.
    std::string load_interpreter(const waa::Challenge &challenge, std::stop_token token) {
        if (!challenge.interpreter_javascript.empty()) {
            if (waa::interpreter_hash(challenge.interpreter_javascript) != challenge.interpreter_hash)
                throw Error(502, "waa_challenge_invalid", "The inline WAA interpreter does not match its digest");
            return challenge.interpreter_javascript;
        }
        if (!cacheable_hash(challenge.interpreter_hash)) throw Error(502, "waa_challenge_invalid", "The WAA interpreter digest is malformed");
        const auto directory = config.data_dir / "runtime" / "waa-interpreters";
        const auto file = directory / (challenge.interpreter_hash + ".js");
        std::error_code missing;
        if (fs::is_regular_file(file, missing)) {
            try {
                auto cached = read_file(file, 8 << 20);
                if (waa::interpreter_hash(cached) == challenge.interpreter_hash) return cached;
            } catch (const std::exception &) {
            }
        }
        const auto &url = challenge.interpreter_url;
        const auto server = host_of(url);
        if (!url.starts_with("https://") || !(server == "google.com" || server.ends_with(".google.com") || server.ends_with(".gstatic.com")))
            throw Error(502, "waa_challenge_invalid", "The WAA interpreter is not served by Google");
        phase = "waa_interpreter";
        const auto response = send_http({"GET", url, sm::script_headers(headers, url), std::nullopt}, token, 60s, 8 << 20);
        if (response.status != 200)
            throw Error(502, "upstream_error", "The WAA interpreter returned HTTP " + std::to_string(response.status));
        if (waa::interpreter_hash(response.body) != challenge.interpreter_hash)
            throw Error(502, "waa_challenge_invalid", "The WAA interpreter does not match its digest");
        try {
            secure_directory(directory);
            atomic_write(file, response.body);
        } catch (const std::exception &) {
            // The cache only saves a download.
        }
        return response.body;
    }

    std::unique_ptr<waa::Runtime> start_vm(const waa::Challenge &challenge, std::stop_token token) {
        auto interpreter = load_interpreter(challenge, token);
        phase = "waa_start";
        waa::Options options;
        options.challenge = challenge;
        options.interpreter = std::move(interpreter);
        auto &profile = options.profile;
        profile = host.profile;
        profile.page_url = page->url;
        profile.globals = page->globals;
        profile.trusted_types = page->trusted_types;
        profile.navigation_start = page->navigation_start;
        profile.navigation = page->navigation;
        profile.dom_loading = page->dom_loading;
        options.pointer = page->pointer;
        profile.document = {{"cookie", sm::document_cookie(http->cookies())},
                            {"lastModified", sm::last_modified(page->loaded, profile.timezone)}};
        if (const auto *origins = session_state.if_contains("origins"); origins && origins->is_array())
            for (const auto &entry : origins->as_array()) {
                if (!entry.is_object() || string_or(entry.as_object(), "origin") != origin) continue;
                if (const auto *items = entry.as_object().if_contains("localStorage"); items && items->is_array())
                    for (const auto &item : items->as_array())
                        if (item.is_object())
                            profile.local_storage[string_or(item.as_object(), "name")] = string_or(item.as_object(), "value");
            }
        // Loads the program asks for, on the runtime's threads. The runtime
        // ends them before it is destroyed, and it is destroyed before the
        // session.
        auto *session = http.get();
        const auto page_headers = headers;
        options.load_image = [session, page_headers](std::string_view url, std::stop_token stop) {
            try {
                // Firefox weighs an image of urgency 5 at 12.
                browser_detail::HttpRequest req{
                    "GET", std::string(url), sm::image_headers(page_headers, url), std::nullopt, 12, false, true};
                const auto response = session->send(std::move(req), stop, 30s, 4 << 20);
                return response.status == 200 && browser_detail::header_value(response.headers, "content-type").starts_with("image/") &&
                       !response.body.empty();
            } catch (const std::exception &) {
                return false;
            }
        };
        options.load_frame = [session, page_headers](std::string_view url, std::stop_token stop) {
            std::string target(url);
            try {
                for (int redirect = 0; redirect <= redirect_limit; ++redirect) {
                    browser_detail::HttpRequest req{
                        "GET", target, sm::frame_headers(page_headers, target), std::nullopt, 22, false, true};
                    const auto response = session->send(std::move(req), stop, 30s, 8 << 20);
                    if (response.status < 300 || response.status >= 400) return true;
                    target = sm::resolve_location(target, browser_detail::header_value(response.headers, "location"));
                    if (target.empty()) return false;
                }
            } catch (const std::exception &) {
            }
            return false;
        };
        // The page's application starts its program once the load event is
        // over.
        if (const auto *end = page->navigation.if_contains("loadEventEnd"); end && end->is_int64()) {
            phase = "page_load_event";
            wait_until(page->navigation_start + std::chrono::milliseconds(end->as_int64()), token);
            phase = "waa_start";
        }
        const auto started = Clock::now();
        DeadlineToken deadline(token, 90s);
        std::unique_ptr<waa::Runtime> runtime;
        try {
            runtime = std::make_unique<waa::Runtime>(std::move(options), deadline.token());
            phase = "waa_settle";
            runtime->settle(deadline.token());
        } catch (const Error &error) {
            if (error.code == "cancelled") {
                check_cancel(token);
                if (deadline.timed_out()) {
                    Error err(504, "waa_timeout", "WAA runtime startup timed out");
                    err.phase = phase;
                    throw err;
                }
            }
            throw;
        }
        ++vms_started;
        if (interpreter_hash != challenge.interpreter_hash)
            emit_log({{"event", "spidermonkey_interpreter"}, {"hash", challenge.interpreter_hash.substr(0, 12)}});
        interpreter_hash = challenge.interpreter_hash;
        emit_log({{"event", "spidermonkey_vm"}, {"account_id", account_id},
                  {"elapsed_ms", std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - started).count()}});
        return runtime;
    }

    // The page with a settled WAA program, renewed once it is 12 hours old
    // with the old program's unbound snapshot, as the page renews it.
    void ensure_vm(const Account &account, std::string_view model, std::stop_token token) {
        ensure_page(account, model, token);
        if (vm && Clock::now() - vm_started < vm_lifetime) return;
        std::vector<std::string> refresh;
        if (vm) {
            phase = "waa_refresh";
            const auto snapshot = sm::run_vm_refresh_snapshot(
                token, 15s, account_id,
                [&](std::stop_token call_token) { return vm->refresh_snapshot(call_token); },
                [&] { vm.reset(); },
                [this](json::object record) { emit_log(std::move(record)); });
            refresh = {interpreter_hash, snapshot};
        }
        phase = "waa_create";
        auto challenge = create_challenge(std::move(refresh), token);
        auto next = start_vm(challenge, token);
        vm = std::move(next);
        vm_started = Clock::now();
        last_status = "gateway_ready";
        phase = "ready";
    }

    // Google rotates session cookies; keep the store's copy current. Best
    // effort; only cancellation propagates.
    void persist_cookies(const Account &account) {
        if (!http || session_state.empty()) return;
        try {
            cookies_saved_at = Clock::now();
            if (http->take_cookie_change()) cookies_dirty = true;
            if (!cookies_dirty) {
                cookie_refresh = "unchanged";
                return;
            }
            const auto *stored = session_state.if_contains("cookies");
            auto merged = browser_detail::refreshed_cookies(stored && stored->is_array() ? stored->as_array() : json::array{}, http->cookies());
            if (merged.empty()) {
                cookie_refresh = "failed";
                return;
            }
            auto refreshed = store.refresh_cookies(account.id, session_state, merged);
            if (!refreshed) {
                cookies_dirty = false;
                cookie_refresh = "unchanged";
                return;
            }
            cookies_dirty = false;
            session_state = std::move(*refreshed);
            account_fingerprint = sha256(json::serialize(session_state) + "\n" + account.auth_user + "\n" + account.email);
            cookie_refresh = "saved";
        } catch (const Error &error) {
            if (error.code == "cancelled") throw;
            cookie_refresh = "failed";
        } catch (...) {
            cookie_refresh = "failed";
        }
    }

    // The CountTokens request the page sends for its prompt box once Run was
    // clicked, in the background, with the benefit tier as GenerateContent's;
    // its answer is not needed.
    void schedule_count_tokens(std::string body, const sm::RpcContext &context) {
        if (follow_up.joinable()) {
            follow_up.request_stop();
            follow_up.join();
        }
        auto *session = http.get();
        HttpRequest request{"POST", std::string(maker_suite) + "CountTokens", sm::rpc_headers(headers, context), std::move(body)};
        follow_up = std::jthread([session, request = std::move(request)](std::stop_token stop) mutable {
            std::mutex wait_mutex;
            std::condition_variable_any wake;
            std::unique_lock lock(wait_mutex);
            if (wake.wait_for(lock, stop, count_tokens_delay, [] { return false; }) || stop.stop_requested()) return;
            try {
                session->send(std::move(request), stop, 15s, 1 << 20);
            } catch (const std::exception &) {
            }
        });
    }

    // The page, and with `program` its settled WAA program.
    void bootstrap(const Account &account, std::string_view model, bool program, std::stop_token token) {
        try {
            if (program) ensure_vm(account, model, token);
            else ensure_page(account, model, token);
        } catch (const Error &error) {
            if (error.code != "cancelled") last_status = "bootstrap_failed";
            throw;
        }
    }
    // The two halves of generate(): a proof for the request's content from
    // the WAA program, and the request sent from the page with a proof.
    struct Content {
        std::string timezone, digest, model, prompt;
        // When the account's page ran the conversation before: the number of
        // its user turns. The page runs it again with Rerun, and the prompt
        // box stays empty.
        std::optional<int> rerun;
    };
    std::optional<Content> pending_experiment;
    Content content_of(const Request &request) const;
    // The same, with the conversation recorded as run by the account's page.
    Content run_content(const Request &request, const Account &account);
    std::string prove(const Content &content, std::stop_token token);
    // The page replaced the element under the pointer again as the response
    // that answered a click ended.
    void close_answer() noexcept;
    void send(const Request &request, const Account &account, const Content &content, std::string_view proof, const EventSink &sink,
              std::stop_token cancel);
};

namespace {
std::mutex staged_experiment_mutex;
std::map<const SpiderMonkeyGateway *, json::object> staged_experiment_sessions;
void clear_staged_experiment_session(const SpiderMonkeyGateway *gateway) noexcept {
    std::lock_guard lock(staged_experiment_mutex);
    staged_experiment_sessions.erase(gateway);
}
std::optional<json::object> take_staged_experiment_session(const SpiderMonkeyGateway *gateway) {
    std::lock_guard lock(staged_experiment_mutex);
    const auto node = staged_experiment_sessions.extract(gateway);
    if (!node) return std::nullopt;
    return std::move(node.mapped());
}
} // namespace
namespace experiment_detail {
void stage_page_session(SpiderMonkeyGateway &gateway, json::object session) {
    std::lock_guard lock(staged_experiment_mutex);
    staged_experiment_sessions[&gateway] = std::move(session);
}
} // namespace experiment_detail

SpiderMonkeyGateway::SpiderMonkeyGateway(const Config &config, Store &store, ProxyPool *proxy_pool)
    : impl_(std::make_unique<Impl>(config, store, proxy_pool)) {}
SpiderMonkeyGateway::~SpiderMonkeyGateway() { clear_staged_experiment_session(this); }

SpiderMonkeyGateway::Impl::Content SpiderMonkeyGateway::Impl::content_of(const Request &request) const {
    Content content;
    content.timezone = host.profile.timezone.empty() ? std::string("UTC") : host.profile.timezone;
    auto wire = encode_request(request, base_template, "", content.timezone);
    content.digest = browser_detail::wire_content_hash(wire);
    content.model = wire.empty() || !wire[0].is_string() ? std::string() : std::string(wire[0].as_string());
    content.prompt = sm::page_prompt(request);
    return content;
}

SpiderMonkeyGateway::Impl::Content SpiderMonkeyGateway::Impl::run_content(const Request &request, const Account &account) {
    auto content = content_of(request);
    if (page_runs.rerun(account.id, request)) {
        content.rerun = sm::user_turns(request);
        content.prompt.clear();
    }
    return content;
}

void SpiderMonkeyGateway::Impl::close_answer() noexcept {
    if (auto *answered = std::exchange(answering, nullptr); answered && answered == vm.get()) answered->replaced();
}

std::string SpiderMonkeyGateway::Impl::prove(const Content &content, std::stop_token token) {
    // The proof binds the request's text, typed into the prompt box and run
    // with a click on Run. A conversation the page ran before runs again with
    // its last turn's Rerun, once the page has clicked; any other request
    // follows a user action.
    phase = "waa_proof";
    const bool run = !content.prompt.empty(), rerun = !run && content.rerun && page->pointer->clicked();
    running = nullptr;
    std::string proof;
    DeadlineToken deadline(token, 45s);
    try {
        const auto call_token = deadline.token();
        if (run) {
            proof = vm->run_proof(content.digest, content.prompt, call_token);
        } else if (rerun) {
            proof = vm->rerun_proof(content.digest, *content.rerun, call_token);
        } else {
            vm->activate(call_token);
            proof = vm->proof(content.digest, content.prompt, call_token);
        }
    } catch (const Error &error) {
        // A program that failed, timed out, or was cancelled is not used again.
        vm.reset();
        if (error.code == "cancelled") {
            check_cancel(token);
            if (deadline.timed_out()) {
                Error err(504, "waa_timeout", "WAA proof timed out");
                err.phase = "waa_proof";
                throw err;
            }
        }
        throw;
    } catch (...) {
        vm.reset();
        throw;
    }
    if (!proof.starts_with('!')) {
        vm.reset();
        throw Error(502, "waa_proof_invalid", "The WAA program returned a malformed proof");
    }
    if (run || rerun) running = vm.get();
    return proof;
}

void SpiderMonkeyGateway::Impl::send(const Request &request, const Account &account, const Content &content, std::string_view proof,
                                     const EventSink &sink, std::stop_token cancel) {
    const auto chunk_bytes = std::min<std::size_t>(32768, config.limits.relay_bytes);
    if (!chunk_bytes) throw Error(500, "invalid_config", "Browser relay byte budget must be positive");
    struct Transfer {
        std::unique_ptr<browser_detail::HttpExchange> exchange;
        std::uint64_t sequence = 0;
        bool headers_ready = false;
        bool done = false;
        long status = 0;
        unsigned retry_after = 0;
        std::string error, error_body, benefit = "unknown";
    } transfer;
    bool counted = false;
    // The click the first GenerateContent answers, if the program that made
    // it is still the page's.
    auto *clicked = std::exchange(running, nullptr);
    if (clicked != vm.get()) clicked = nullptr;
    struct CloseAnswer {
        Impl &impl;
        ~CloseAnswer() { impl.close_answer(); }
    } close_answer_at_end{*this};
    browser_detail::GenerationIO io;
    io.encode = [&](std::string_view checkpoint) {
        return json::serialize(encode_request(request, base_template, proof, content.timezone, checkpoint));
    };
    io.start = [&](std::string_view body, const std::function<void()> &check) {
        check();
        transfer = {};
        phase = "request_authorization";
        refresh_tier(cancel);
        auto context = rpc_context(true);
        transfer.benefit = fresh_tier();
        context.tier = std::string(sm::tier_header(transfer.benefit));
        if (!counted && !content.prompt.empty() && !content.model.empty()) {
            counted = true;
            schedule_count_tokens(sm::count_tokens_body(content.model, content.prompt), context);
        }
        HttpRequest upload{"POST", std::string(maker_suite) + "GenerateContent", sm::rpc_headers(headers, context), std::string(body)};
        check();
        phase = "generation_start";
        try {
            transfer.exchange = http->start(std::move(upload), cancel);
        } catch (const Error &error) {
            note_proxy_failure(error);
            throw;
        }
    };
    io.next_step = [&](std::uint64_t) -> browser_detail::RelayStep {
        if (!transfer.done && transfer.exchange && !transfer.headers_ready) {
            try {
                if (!transfer.exchange->poll_headers(250ms, cancel)) {
                    browser_detail::RelayStep waiting;
                    waiting.benefit_tier = transfer.benefit;
                    return waiting;
                }
            } catch (const Error &error) {
                note_proxy_failure(error);
                throw;
            }
            transfer.headers_ready = true;
            // Run turned into Stop; Rerun removed the last turn.
            if (auto *answered = std::exchange(clicked, nullptr)) {
                answered->replaced();
                answering = answered;
            }
            transfer.status = transfer.exchange->status();
            if (transfer.status > 0) note_proxy_success();
            transfer.retry_after = retry_after(transfer.exchange->headers());
            if (transfer.status < 200 || transfer.status >= 300) {
                // At most 8 KiB, for classification only.
                const auto deadline = Clock::now() + 5s;
                while (transfer.error_body.size() < 8192 && Clock::now() < deadline) {
                    const auto bytes = transfer.exchange->read(8192 - transfer.error_body.size(), 250ms, cancel);
                    if (!bytes) continue;
                    if (bytes->empty()) break;
                    transfer.error_body += *bytes;
                }
                transfer.exchange.reset();
                close_answer();
                transfer.error = "upstream_http_" + std::to_string(transfer.status);
                transfer.done = true;
            }
            phase = "generation_read";
        }
        browser_detail::RelayStep step;
        step.done = transfer.done;
        step.status = transfer.status;
        step.retry_after = transfer.retry_after;
        step.error = transfer.error;
        step.error_body = transfer.error_body;
        step.benefit_tier = transfer.benefit;
        if (transfer.done || !transfer.exchange) {
            step.done = true;
            return step;
        }
        auto bytes = transfer.exchange->read(chunk_bytes, 250ms, cancel);
        if (!bytes) return step;
        if (bytes->empty()) {
            transfer.exchange.reset();
            close_answer();
            transfer.done = true;
            step.done = true;
            return step;
        }
        step.sequence = ++transfer.sequence;
        step.bytes = std::move(*bytes);
        return step;
    };
    io.abort = [&] {
        transfer.exchange.reset();
        close_answer();
        transfer.done = true;
    };
    io.completed = [&] {
        phase = "generation_complete";
        if (Clock::now() - cookies_saved_at >= 300s) persist_cookies(account);
    };
    browser_detail::run_generation(request, config.limits, config.continuation_retry_enabled, io, sink, cancel);
    phase = "ready";
}

void SpiderMonkeyGateway::generate(const Request &request, const Account &account, const EventSink &sink, std::stop_token cancel) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    impl.bootstrap(account, request.model, true, cancel);
    const auto content = impl.run_content(request, account);
    const auto proof = impl.prove(content, cancel);
    impl.send(request, account, content, proof, sink, cancel);
}

std::string SpiderMonkeyGateway::experiment_proof(const Request &request, const Account &account, std::stop_token cancel) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    impl.bootstrap(account, request.model, true, cancel);
    auto content = impl.run_content(request, account);
    auto proof = impl.prove(content, cancel);
    impl.pending_experiment = std::move(content);
    return proof;
}

void SpiderMonkeyGateway::experiment_send(const Request &request, const Account &account, std::string_view proof, const EventSink &sink,
                                          std::stop_token cancel) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    if (auto staged = take_staged_experiment_session(this)) {
        impl.adopt_experiment_page(account, *staged);
    } else if (impl.adopted_page_id.empty() || !impl.http || !impl.page) {
        // The page and its RPC context, without starting a program.
        impl.bootstrap(account, request.model, false, cancel);
    }
    const auto content = impl.pending_experiment ? *std::exchange(impl.pending_experiment, std::nullopt) : impl.content_of(request);
    impl.send(request, account, content, proof, sink, cancel);
}

json::array SpiderMonkeyGateway::models(const Account &account, std::stop_token cancel) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    impl.ensure_page(account, {}, cancel);
    impl.refresh_tier(cancel);
    auto context = impl.rpc_context(true);
    context.tier = std::string(sm::tier_header(impl.fresh_tier()));
    const auto response = impl.rpc("ListModels", "[]", context, cancel, 30s);
    if (auto failure = sm::page_rpc_failure("ListModels", response.status, response.body)) throw *failure;
    auto models = sm::discovered_models(response.body);
    impl.models_discovered = true;
    return models;
}

json::object SpiderMonkeyGateway::probe(const Account &account, std::stop_token cancel) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    impl.ensure_page(account, {}, cancel);
    impl.refresh_tier(cancel);
    const auto &email = impl.page->email;
    return {{"accountId", account.id}, {"email", email}, {"ready", true}, {"login", false}, {"identityReady", !email.empty()},
            {"identityAmbiguous", false}, {"status", email.empty() ? "identity_unverified" : "ready"}, {"generationVerified", false},
            {"benefitTier", impl.fresh_tier()}};
}

std::string SpiderMonkeyGateway::benefit_tier(const Account &account) {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    if (impl.account_id != account.id || !impl.page) return {};
    const auto tier = impl.fresh_tier();
    return tier == "unknown" ? std::string() : tier;
}

json::object SpiderMonkeyGateway::diagnostics() {
    std::unique_lock lock(impl_->mutex, std::try_to_lock);
    if (!lock.owns_lock()) return {{"status", "busy"}, {"phase", "active"}, {"backend", "spidermonkey"}};
    const auto &impl = *impl_;
    json::value vm = nullptr;
    if (impl.vm)
        vm = json::object{{"ageSeconds", std::chrono::duration_cast<std::chrono::seconds>(Clock::now() - impl.vm_started).count()},
                          {"interpreter", impl.interpreter_hash.substr(0, 12)}};
    json::value identity = nullptr;
    if (impl.http) {
        if (impl.active_identity && impl.active_identity->identity) identity = impl.identity_summary(*impl.active_identity->identity);
        else identity = json::object{{"platform", impl.platform}, {"userAgent", impl.headers.user_agent}};
    }
    const std::string &effective_proxy_url = impl.http ? impl.active_proxy_url : impl.config.proxy;
    return {{"status", impl.last_status}, {"phase", impl.phase}, {"backend", "spidermonkey"},
            {"running", impl.vm != nullptr}, {"pageLoaded", impl.page.has_value()}, {"vm", std::move(vm)},
            {"vmsStarted", impl.vms_started}, {"claimedFirefox", claimed_firefox}, {"host", waa::host_versions()},
            // Below HTTP, requests carry Firefox's fingerprints only in a
            // build with curl-impersonate.
            {"network", HttpSession::firefox_fingerprint() ? "curl-impersonate" : "libcurl"},
            {"networkStack", HttpSession::network_stack()}, {"benefitTier", impl.fresh_tier()},
            {"modelDiscovery", impl.models_discovered ? "live_rpc" : "not_loaded"}, {"cookieRefresh", impl.cookie_refresh},
            {"proxy", json::object{{"mode", effective_proxy_url.empty() ? "none" : "direct"}}}, {"identity", std::move(identity)}};
}

void SpiderMonkeyGateway::reconfigure(const Config &config) {
    std::lock_guard lock(impl_->mutex);
    impl_->config.proxy = config.proxy;
    impl_->config.browser_proxy_relay = config.browser_proxy_relay;
    impl_->config.proxy_pool = config.proxy_pool;
    impl_->config.model_aliases = config.model_aliases;
    impl_->config.model_defaults = config.model_defaults;
    impl_->config.default_safety_threshold = config.default_safety_threshold;
    impl_->config.continuation_retry_enabled = config.continuation_retry_enabled;
    impl_->config.limits.object_bytes = config.limits.object_bytes;
    impl_->config.limits.relay_bytes = config.limits.relay_bytes;
    impl_->config.limits.response_header_seconds = config.limits.response_header_seconds;
    impl_->config.limits.generation_seconds = config.limits.generation_seconds;
    impl_->config.limits.stream_idle_seconds = config.limits.stream_idle_seconds;
    impl_->config.limits.max_continuation_retries = config.limits.max_continuation_retries;
}

void SpiderMonkeyGateway::set_log_sink(LogSink sink) {
    std::lock_guard lock(impl_->log_sink_mutex);
    impl_->log_sink = std::move(sink);
}

void SpiderMonkeyGateway::close() {
    clear_staged_experiment_session(this);
    std::lock_guard lock(impl_->mutex);
    impl_->close();
}

void SpiderMonkeyGateway::reset_session() {
    clear_staged_experiment_session(this);
    std::lock_guard lock(impl_->mutex);
    // A new page and program on the same connections and cookies.
    impl_->drop_page();
    impl_->last_status = "session_reset";
    impl_->phase = "idle";
}

bool SpiderMonkeyGateway::release_idle() {
    std::lock_guard lock(impl_->mutex);
    auto &impl = *impl_;
    if (!impl.http) return false;
    if (!impl.account_id.empty()) try {
            impl.persist_cookies(impl.store.account(impl.account_id));
        } catch (...) {
        }
    impl.close();
    impl.last_status = "idle_closed";
    return true;
}
} // namespace ais2api
