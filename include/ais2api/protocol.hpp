// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#pragma once
#include "store.hpp"
namespace ais2api {
// Shared classification for client finish reasons and request accounting.
bool content_filtered(std::string_view reason);
// Returns event["promptFeedback"]["blockReason"] when non-empty and not
// "BLOCK_REASON_UNSPECIFIED", otherwise "".
std::string prompt_block_reason(const json::object& event);
enum class Protocol { gemini, openai };
struct Request {
    Protocol protocol = Protocol::gemini;
    std::string model, principal;
    bool stream = false;
    bool include_usage = false;
    bool include_thoughts = true;
    // Gemini 4 total output budget, including thoughts and continuation rounds.
    // Other model families do not use the verified private continuation mapping.
    std::optional<std::int64_t> output_budget;
    json::array ignored_parameters;
    json::object gemini;
    // Function name -> argument paths the schema adapter turned into JSON text
    // (see prepare_schema); decode_json_text_args restores them.
    json::object json_text_args;
};
struct GenerationEvent {
    enum class Kind { chunk, round_finished, continuation_started, continuation_failed,
                      continuation_retry_started, stream_diagnostic };
    Kind kind = Kind::chunk;
    json::object data;
    GenerationEvent(json::object value) : data(std::move(value)) {}
    GenerationEvent(Kind type, json::object value = {}) : kind(type), data(std::move(value)) {}
};
using EventSink = std::function<void(GenerationEvent)>;
inline constexpr std::int64_t studio_round_tokens = 32768;
Request normalize_gemini(std::string model, const json::object& body, bool stream, const Config& config);
// A requested model name after one `model_aliases` lookup, the `models/`
// prefix and a trailing thinking suffix "<model>(<value>)". `model` may still
// end in "-search". `thinking` is the lowercase suffix value, empty without
// one; a suffix on the requested name replaces one on the alias target.
struct ModelSelection {
    std::string model;
    std::string thinking;
};
ModelSelection resolve_model(std::string_view requested, const Config& config);
// Throws Error 400 invalid_argument unless `target` is a usable
// `model_aliases` value: a valid model name with an optional valid suffix.
void validate_model_target(std::string_view target);
// Throws Error 400 invalid_config unless `model_defaults` maps valid model ids
// or "*" to Gemini request default objects with valid top-level keys/types.
void validate_model_defaults(const json::object& model_defaults);
// Whether this model (after aliases, `models/`, a thinking suffix and
// `-search`) supports XHIGH.
bool supports_xhigh_thinking(std::string_view model, const Config& config = {});
// Whether model listings add a "<id>-search" variant (Google Search on by
// default) for this discovered or configured model entry.
bool lists_search_variant(std::string_view id, const json::object& entry);
Request normalize_openai(const json::object& body, const Config& config, Store* store = nullptr, std::string principal = {});
json::array encode_contents(const json::array& contents);
json::array encode_schema(const json::object& schema);
json::array encode_request(const Request &request, const json::array &base_template,
                           std::string_view browser_snapshot, std::string_view timezone = "UTC",
                           std::string_view continuation_token = {});
// Wire locations skipped while decoding (unknown or malformed non-function
// slots) are reported under this internal key so the service can log them;
// take_upstream_ignored removes it before the event reaches a client.
inline constexpr std::string_view upstream_ignored_key = "ais2apiUpstreamIgnored";
// Internal checkpoint: NativeContinuation consumes it before invoking EventSink.
inline constexpr std::string_view continuation_token_key = "ais2apiContinuationToken";
json::object decode_chunk(const json::value& wire_chunk);
json::array take_upstream_ignored(json::object& event);
void filter_thoughts(json::object& event);
// Parses the JSON text the model wrote for schema-less arguments back into
// values; text that is not valid JSON stays a string.
void decode_json_text_args(json::object& event, const json::object& json_text_args);
// Converts decoded usage to the public Gemini API form for native responses.
// Internally candidatesTokenCount includes thoughtsTokenCount; the public field
// excludes it, and zero thought/cache counts are omitted.
void official_usage(json::object& event);
// Sum final per-round snapshots, not successive snapshots from the same round.
json::object add_usage(const json::object &completed, const json::object &current);
bool has_content(const json::object& event);
// Merges one streamed event into `aggregate`, failing without changes when the
// result would exceed `byte_limit` serialized bytes. A caller merging a whole
// stream passes `size_bound`, an upper bound on the aggregate's serialized size
// (2 for an empty object) that this function maintains, to avoid re-measuring
// the aggregate on every event.
void merge_event(json::object& aggregate, const json::object& event, std::size_t byte_limit,
                 std::size_t* size_bound = nullptr);
// Whether merging appends part `b` to the preceding part `a` as one text part.
bool joins_text(const json::object& a, const json::object& b);
// The size_bound growth merge_event allows for an event with these counts of
// candidates and content parts.
std::size_t merge_growth_bound(const json::object& event, std::size_t candidates, std::size_t parts);
// Tool call ids this service issues: "call_gemini_" + base64url of
// [upstream id or null, thought signature or null, nonce]. Other ids pass
// through unchanged with `encoded` unset.
struct ClientCall {
    std::string id;
    std::optional<std::string> signature;
    bool encoded = false;
};
ClientCall client_call(std::string id);
std::string signed_call_id(std::string_view id, const json::value &signature, std::string nonce);
struct OpenAIStreamState {
    json::object tool_indices;
    bool saw_tool_calls = false;
};
json::object openai_response(const json::object& gemini, std::string_view model, std::string_view id, Store* store = nullptr, std::string_view principal = {});
json::object openai_delta(const json::object& gemini_delta, std::string_view model, std::string_view id, Store* store = nullptr, std::string_view principal = {}, OpenAIStreamState* stream_state = nullptr);
class WireStreamParser {
public:
    explicit WireStreamParser(std::size_t max_object_bytes = 64 * 1024 * 1024);
    void feed(std::string_view bytes, const std::function<void(json::value)>& emit,
              const std::function<void(json::value)>& emit_status = {});
    bool complete() const;
    void finish();
    std::size_t buffered_bytes() const;
private:
    std::size_t limit_, depth_ = 0;
    std::string buffer_, preamble_;
    bool quoted_ = false, escaped_ = false, started_ = false, prefix_done_ = false,
         collecting_status_ = false;
    std::size_t collecting_depth_ = 0;
};
}
