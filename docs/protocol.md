# 协议合同

本文定义四种数据 API（Gemini、OpenAI Chat Completions、OpenAI Responses、Anthropic Messages）的支持范围与转换规则。面向使用者的简要说明见 [客户端接入](clients.md)。

本项目的实现是独立编写的 C++ 代码。参考项目的 `docs/WIRE_SPECIFICATION.md` 仅作为上游协议的描述来源，没有复用其实现或测试样例。上游协议细节集中在 `src/protocol.cpp`，Responses 适配器位于 `src/responses.cpp`，Anthropic 适配器位于 `src/anthropic.cpp`。

## 总体流程

所有 API 适配器先把请求归一化为标准 Gemini 请求对象，再由浏览器传输层基于页面中实时捕获的模板重新编码为 JSPB 请求：

- 每次请求都会替换或清空模板中已知的生成字段、contents、model、签名、系统提示、tools 与缓存内容字段；未知字段保留，以兼容上游变化。
- [模型别名](#模型别名)（`model_aliases`）与模型名末尾的[思考强度后缀](#思考强度后缀)在编码前解析。
- 服务不保存聊天历史，客户端每次提交完整历史，可以任意编辑或删除单条消息。

## Gemini 路由

原生 Gemini 模型路由允许重复的 `/v1beta` 前缀，以及版本段之后紧跟的多余斜杠，例如 `/v1beta/v1beta/models` 和 `/v1beta//v1beta/models/MODEL:streamGenerateContent`。这是为了兼容末尾已经带 `/v1beta/` 的 SillyTavern 代理地址。列表、详情、普通生成和 SSE 请求都使用标准的 `/v1beta/models` 处理逻辑，鉴权不变。模型资源名、查询字符串、其他 API 版本和非 Gemini 路由不做归一化。

## 模型发现

模型发现与生成引导相互独立：等待所选账号身份确认后，捕获页面真实的 ListModels 请求（fetch 或 XHR），重放前检查账号槽位。它不需要提示词编辑器、Run 按钮、生成模板或快照服务。

- 手动刷新每次重新请求上游；校验并完整保存后返回 `saved`，记录按账号持久保留，不随浏览器退出或服务重启消失。
- `/v1/models`、`/v1beta/models` 及模型详情读取本地清单，不启动浏览器或排队发现。读取现存账号中最近一次保存的清单，不随账号切换或轮换变化；没有任何保存记录时返回显式配置的 `configured_models`（`configured`），二者都没有时返回空列表。
- 刷新使用当前账号，其次是首选账号，再次是第一个账号，跳过已禁用、已过期或整体冷却中的账号。刷新失败或保存失败明确报告错误并保留旧结果，备用配置不作为发现结果保存。
- 导入的账号尚无清单时，导入成功后在后台队列中自动发现一次（每批最多一次）。
- 页面身份缺失或不明确，与“确认是另一个账号”是两种情况，都不允许跨账号复用结果。
- 不会虚构模型目录或 API Key。

## 内容与消息

支持的 Gemini 内容部件：`text`、`inlineData`、`functionCall`、`functionResponse`、`executableCode`、`codeExecutionResult`。

- 每个部件保留各自的 `thought` 标志和 `thoughtSignature`。
- `inlineData.data` 输出为标准 Base64；编码前移除传输中的空白字符，并将 URL-safe Base64 字符还原为标准字母表并补齐填充。
- 函数值使用带类型的 protobuf Struct/Value 编码，正确处理 null、嵌套对象、布尔值、空列表与单元素列表。
- `fileData` 与 Files API 明确不支持。
- 每条 content 作为独立的 user/model 消息保留在原位置，包括连续的同角色消息。
- `systemInstruction` 单独编码（上游以 user 角色表示）。
- 未提供 tools 或 tools 为空时不启用任何工具，也不会插入搜索或分隔消息；[搜索模型](#search-models) 除外。
- 函数结果中的文本/内联数据附件会展开为相邻的内容部件。

示例与客户端限制见 [真 role 与思考签名](true-role.md)。

## 生成参数

### 思考

- `thinkingLevel` 不区分大小写。未指定时按官方思考指南的模型默认值补全：非图片的 `gemini-4-hydrogen*` 与 `gemini-4-neon*` 为 `HIGH`；其他 `gemini-4*`、`gemini-3.6-flash*`、`gemini-3.8-flash*` 为 `MEDIUM`；`gemini-3.1-flash-lite*`、`gemini-3.5-flash-lite*` 与 id 中含 `image` 的模型为 `MINIMAL`；其他文本模型为 `HIGH`（与参考项目一致）。判断使用解析别名、去掉思考后缀与 `-search` 后缀的模型 id，不区分大小写。
- `includeThoughts` 接受布尔值，与官方一致默认为 `false`：原生 Gemini 接口只在请求或 `model_defaults` 设为 `true` 时返回思考文本。被隐藏的思考在聚合或 SSE 输出前移除，带签名的思考部件变为官方使用的空文本签名部件 `{"text":"","thoughtSignature":...}`，函数调用和 usage 保留；它不会关闭模型推理。Chat Completions 与 Responses 默认仍输出思考（`reasoning_content` / reasoning 项）。
- Gemini 4（`gemini-4*`）与官方规则一致：拒绝 `thinkingLevel: MINIMAL`；`thinkingLevel: XHIGH`（及别名 `EXTRA_HIGH`）仅支持非图片的 `gemini-4-hydrogen*` 与 `gemini-4-neon*`，其他模型返回 400；请求同时提供 `thinkingLevel` 与 `thinkingBudget` 时返回 400；只提供 `thinkingBudget: 0` 时映射为 `LOW`（无法关闭思考，取最接近的等级）。官方没有公开其他预算值到等级的阈值，因此其他单独的预算值保持模型默认等级。
- 除上述 Gemini 4 映射外，`thinkingBudget`（≥ -1 的整数）与 `seed`（整数）为兼容原生 Gemini 客户端而接受，但**被忽略**：私有上游没有经过验证的对应字段。字段名（不含值）记录在 `generation_parameters_ignored` 日志中。`thinkingBudget: 0` 在其他模型上不会关闭推理，也不会取消默认等级。

### 思考强度后缀

客户端没有思考强度设置时，可以写进模型名：`<模型>(<值>)`，例如 `gemini-4-argon(low)`、`gemini-4-hydrogen(xhigh)`。原生 Gemini（模型名在 URL 中，括号可以写成 `%28`、`%29`）、Chat Completions、Responses、Anthropic Messages 与 `/v1/messages/count_tokens` 都支持。值不区分大小写：

| 值 | 效果 |
|---|---|
| `minimal`、`low`、`medium`、`high` | 对应的 `thinkingLevel`，规则同上（例如 Gemini 4 拒绝 `minimal`） |
| `xhigh`、`extra_high` | `XHIGH`，只支持非图片的 `gemini-4-hydrogen*` 与 `gemini-4-neon*`，其他模型返回 400 |
| `max` | 支持 `XHIGH` 的模型为 `XHIGH`，其他模型为 `HIGH`（与 Anthropic 的 `effort: max` 一致） |
| `none`、非负整数（最多 9 位） | 等同 `thinkingBudget: 0` 或该数值：Gemini 4 上的 0 映射为 `LOW`，其他情况按上文被忽略并记录 |
| `auto`、`-1` | 使用模型默认等级 |

- 后缀覆盖请求体中的思考强度与预算：原生 `thinkingLevel` / `thinkingBudget`（含 `ais2api.gemini` 扩展）、Chat 的 `reasoning_effort`、Responses 的 `reasoning.effort`、Anthropic 的 `output_config.effort`。被覆盖的值不再按模型校验，也不记为忽略参数。是否返回思考文本（`includeThoughts`、Anthropic 的 `thinking`）不受影响。
- 带 `-search` 时后缀写在最后，例如 `gemini-3.8-flash-search(low)`。
- 去掉后缀的模型 id 用于账号调度、`model_defaults`、价格、请求记录的 `model` 和响应中的 `model`；请求记录的 `requested_model` 保留原样。`model_defaults` 只补全请求里缺少的字段，因此 `auto` 之后仍可由它设置等级。
- 其他值、空括号或括号不成对时返回 400 `invalid_argument`。模型列表不展开带后缀的条目。

### 总输出预算与自动续接

Gemini 4（`gemini-4*`）的 `maxOutputTokens` 表示整次回答的输出预算，包含思考与后续轮次。未指定时保持 32768；客户端或 `model_defaults` 明确设置更大值才自动续接。Chat Completions 的 `max_tokens` / `max_completion_tokens` 和 Responses 的 `max_output_tokens` 使用同一规则。超过 1048576 的 Gemini 4 预算返回 400；这个上下文上界不是对实际可生成长度的保证，输入也会占用模型上下文。

网页私有协议的已验证路径是：首轮发送 `min(总预算, 32768)`，启用生成配置索引 45；收到 `MAX_TOKENS` 和 candidate 索引 8 的检查点后，用 request 索引 16 携带检查点，后续轮次发送原总预算。后续请求保留原 contents、设置、账号与本次 snapshot，每轮正常更新认证。请求索引 10 省略，首轮清除模板遗留的检查点。私有索引仅由编解码层处理。网页的 32K 分轮和公开 API 的 `CONTINUATION` 不是同一套线上报文，不推测公开枚举在私有协议中的编号。

各轮属于同一次客户端调用，正文即时传递，响应 ID 保持一致；正常结束原因（如 `STOP`、`MAX_TOKENS`）在单轮结束后再对客户端可见，而不可续接的内容拦截终态（`PROHIBITED_CONTENT`、`SAFETY`、`promptFeedback.blockReason` 等）在有预算模式下也会立即透传，不再扣留到上游 EOF。正常停止、工具调用完成、内容拦截或总预算耗尽时结束。续接检查点只在本次生成的内存中使用，不进入客户端、日志或请求数据库；记录保留轮次类型与用量。不提供跨请求的手动恢复接口，客户端请求中的 `continuationToken` 仍按未知字段拒绝。

达到单轮上限但总预算尚有余额时，缺少检查点、缺少可信用量、重复检查点或无 token 进展均返回明确错误。仅思考有 token 进展也可以续接。最多执行 32 轮，以限制异常短检查点造成的循环；达到该界限返回 `continuation_limit`。取消、对象大小限制和背压贯穿所有轮次。每轮等待上游 `GenerateContent` 响应头的时间受 `limits.response_header_seconds`（默认 120 秒，热更新）约束，超时返回 `504 upstream_timeout`；非流式 `limits.generation_seconds` 从首轮收到上游响应头后开始计时（鉴权、首轮上传与首轮等待响应头不计入，但后续续接轮次的响应头等待仍受该总时限约束），不因续接或补试重置，也不受 `limits.stream_idle_seconds` 截断；长生成可采用流式接口（收到响应头后仅受 `limits.stream_idle_seconds` 空闲时限约束），或明确调整非流式总时限。最后一轮上游报告的输出超过剩余预算时，已经送出的回答照常以上游结束原因结束，网关记录一次 `output_budget_exceeded` 警告日志（含预算与累计输出），不把回答改为错误。

内部错误保留原错误，不再根据输出量推测为 `MAX_TOKENS`。续接失败后不换号重写已经开始的回答；无输出前的既有失败重试规则不变，续接不消耗 `max_attempts` 的重试次数。

成功首轮之后，续接遇到普通 HTTP 403（`permission_denied`），且发送时权益档位已确认、桥接传输已结束、没有待处理块、当前执行没有收到任何生成流字节时，可原样补试该续轮。`continuation_retry_enabled` 默认开启；`limits.max_continuation_retries` 默认 1，允许 1–16，表示整条客户端请求共享的额外补试次数，后续轮次只可使用剩余额度。关闭时保留次数且不影响正常续接。设置保存后从下一条生成生效，当前回答保持原额度；32 轮上限仍按完成的生成轮次计算。补试复用原账号、页面、请求体、snapshot 和检查点，正常更新认证；每次等待至少 2 秒，有效且更长的 `Retry-After` 优先，但不得超过原非流式总期限或当前续轮空闲期限。等待可取消，补试不重置任何预算或期限。

HTTP 错误体不算生成流；任何生成流字节都排除补试，包括未解析片段、仅元数据、被隐藏的思考和工具/图片数据。首轮 403、权益档位未知、HTTP 200 内的 RPC 错误、内容拦截及其他错误不由这条规则恢复。次数耗尽或已收到生成流字节后失败时，沿用部分结果和原错误返回。补试不保证上游接受，也不证明失败尝试没有消耗；未知用量与费用保留未知。

用量在每轮内取最新快照，跨轮相加，包含重复处理的上下文；它表示累计消费，不是当前上下文长度。这与 [Google long-decode 文档](https://ai.google.dev/gemini-api/docs/generate-content/long-decode) 的总预算和累计用量口径一致。私有映射仅对 Gemini 4 启用；其他模型继续沿用现有单轮行为。

### 字段别名与取值

- 请求容器、内容部件、生成设置和工具声明接受对应的 snake_case 写法（包括 SillyTavern 的 `function_declarations` 与 `google_search`）。同一字段出现两种拼写时报错，而不是任选其一。调用方自己的函数参数、返回值和 schema 属性名保持原样。
- `candidateCount: 1` 按单候选处理，其他值报错。
- `responseModalities` 不区分大小写。文字与图片同时输出时按 `IMAGE,TEXT` 的规范顺序编码。
- 已废弃的 `HARM_CATEGORY_CIVIC_INTEGRITY` 仅在 `OFF` 或 `BLOCK_NONE` 时作为无操作接受；启用该类别或其他不支持的类别仍报错。四个受支持的安全类别保留请求的阈值。
- 原生模型列表与详情始终提供非空的 `displayName`，缺失时回退为模型 id。

### 支持的设置与默认值

生成设置包括：采样参数、停止序列、token 上限、响应 MIME/schema、惩罚项、logprobs 请求标志、文字/图片模态、思考配置、媒体分辨率以及图片宽高比与尺寸。

- `model_defaults` 中与模型 id 精确匹配的条目逐项填充缺失的生成与思考字段，请求中显式提供的字段优先。
- 省略 `safetySettings` 时，Gemini/Gemma 文本模型的四个安全类别默认为 `OFF`。
- 图片模型默认只输出 `IMAGE`，并按参考项目的传输规则省略安全设置、响应 MIME/schema 和媒体分辨率。
- 请求 logprobs 不保证返回 logprob 详情，该上游响应字段没有文档。

### 响应解析

响应部件采用宽松解析（与参考客户端一致）：

- 未知槽位，以及格式异常的非函数载荷（文本、内联数据、代码、执行结果、签名）会被跳过，而不是让整个生成失败。
- 格式异常的函数调用或函数结果仍以 `invalid_upstream` 失败。
- 被跳过的位置（如 `part[9]`、`candidate[9]`、`candidate[1]`、`chunk[1]`、`promptFeedback[0]`，不含内容）每个请求记录一次 `upstream_fields_ignored` 日志。
- 代码部件按 `[languageCode, source]`、执行结果按 `[outcomeCode, output]` 解析，枚举值原样保留。

<a id="prompt-feedback"></a>

### 输入反馈（PromptFeedback）与内容拦截

上游线路帧的最外层索引 `1`（`chunk[1]`）对应 `PromptFeedback` 数组，按以下规则解码：

- `chunk[1][0]`（`block_reason`）：`0` 或 `null` 表示未拦截（不写入 `blockReason`）；`1` → `SAFETY`、`2` → `OTHER`、`3` → `BLOCKLIST`、`4` → `PROHIBITED_CONTENT`、`5` → `IMAGE_SAFETY`；未知正整数（`> 5`）兜底映射为 `OTHER` 并记入 `upstream_fields_ignored`（`promptFeedback[0]`）；负数或非数字记入 `promptFeedback[0]` 且不生成 `blockReason`。
- `chunk[1][1]`（`safety_ratings`）：非空数组保存为 `promptFeedback.ais2api.wireSafetyRatings`（与候选级的 `candidate.ais2api.wireSafetyRatings` 一致）。
- `chunk[1][2]`（`block_reason_message`）：非空字符串保存为 `promptFeedback.blockReasonMessage`。
- 非数组的 `chunk[1]`、类型不符的槽位或索引 `> 2` 的非空槽位均记入 `upstream_fields_ignored`。同一响应多个数据块均带 `promptFeedback` 时逐键合并，避免后续 `blockReason` 覆盖前序帧的 `ais2api` 元数据。

终态判定与四套协议的拦截返回行为：

- **未拦截的 `promptFeedback`**：不含有效 `blockReason`（为空或 `BLOCK_REASON_UNSPECIFIED`，例如只带 `ais2api.wireSafetyRatings`）时原样透传，**不视为终态**；若整条响应也未收到有效的候选 `finishReason`，仍以 `502 incomplete_upstream` 失败。
- **有效拦截（含 `blockReason`）**：视为上游已给出明确终态，在 Gemini 4 有预算模式下同样立即透传而不扣留，禁止自动续接，**不触发重试，也不惩罚或冷却账号**；若上游在发出拦截终态后挂起不发 EOF，传输层会在短收尾窗口（外层 `]]` 已闭合 1 秒、未闭合 2 秒）后主动中止并干净结束流式响应；四套接口均以 HTTP `200` 返回结构化过滤终态：
  - **Gemini 原生**（`:generateContent` / `:streamGenerateContent`）：输出 `promptFeedback`（含 `blockReason` 及可选的 `blockReasonMessage`、`ais2api.wireSafetyRatings`，以及可能存在的 `usageMetadata`、`responseId`）。在产生任何候选之前被拦截时省略 `candidates`；流中途已有候选内容后再被拦截时，保留已输出内容，并在终态帧同时提供补全了拦截 `finishReason`（及可选 `finishMessage`）的 `candidates[0]` 与 `promptFeedback`。
  - **OpenAI Chat Completions**：返回 `finish_reason: "content_filter"`（即使 `blockReason` 为 `OTHER`）。无候选即被拦截时，非流式返回单条空内容选择（`index: 0`、`message: {"role": "assistant", "content": ""}`、`finish_reason: "content_filter"`、`logprobs: null`），流式发出带 `finish_reason: "content_filter"`（及 `ais2api.gemini_delta`）的增量块；流中途被拦截时保留已有内容并以 `finish_reason: "content_filter"` 结束。
  - **OpenAI Responses**：返回 `status: "incomplete"`、`incomplete_details: {"reason": "content_filter"}`。无候选即被拦截时，非流式 `output` 为 `[]`，流式依次发出 `response.created` → `response.in_progress` → `response.incomplete`；流中途被拦截时将已有输出项标为 `incomplete` 并以 `response.incomplete` 结束。
  - **Anthropic Messages**：流式与非流式统一以 `stop_reason: "refusal"` 结束；流中途被拦截时保留已输出内容块。
- **请求历史**：输入级与候选级内容拦截统一记为 `status: "failed"`、`error: "content_filter"`、`attempts[].completed: true`（候选结束原因为空时写入对应拦截枚举名）。

## JSON Schema

各 API 的工具参数与响应格式共用同一个 schema 适配器。

**直接支持**：具体的 string/number/integer/boolean/array/object 类型、可空类型数组、嵌套 properties/items、enum/required、长度与数值范围、pattern、example、oneOf/anyOf/allOf/not 以及 propertyOrdering。Gemini 还接受 `responseJsonSchema` / `response_json_schema` 作为 `responseSchema` 的替代，两者同时出现时报错。

**本地引用**：本地 JSON Pointer 形式的 `$ref`、`$defs` 与 `definitions` 会被展开（支持 `~0` / `~1` 转义）。远程、递归、无法解析或与同级字段冲突的引用明确报错。展开上限为深度 64、4096 个节点、累计 8 MiB。

**降级为描述提示**（仅限非 strict schema）：`additionalProperties`（布尔或 schema）、`title`、`default` 与非字符串的标量 enum 会被接受。私有上游没有对应字段，因此这些约束会转为描述中的提示文字；`$schema`、`$id`、`$comment` 直接省略。被降级的关键字去重后记录在 `generation_parameters_ignored` 中（不记录属性名或值）。这只是对模型的提示，不是强制约束，客户端必须自行校验模型输出和工具参数。

**exclusive 边界**：上游只有闭区间的 `minimum` / `maximum`。integer 的 `exclusiveMinimum` / `exclusiveMaximum`（包括 Draft 4 的布尔写法）精确换算，例如 `exclusiveMinimum: 0` 变为 `minimum: 1`，小数边界取整到区间内最近的整数；不记录为舍弃。其他类型写成同值的 `minimum` / `maximum`，并在描述中提示“Must be greater than …”或“Must be less than …”，同时记入 `generation_parameters_ignored`。已有更严的闭区间边界时只保留它。

**任意 JSON 值**：嵌套位置上只有描述的子 schema（例如 `{}` 或 `{"description":"…"}`，也包括引用到这类定义的 `$ref`）表示任意 JSON 值。上游没有对应的类型，因此声明为 string，并在描述中提示模型用 JSON 文本填写。对函数参数，从根经 properties 和 items 能到达的这类位置，在返回给客户端前会把模型写的 JSON 文本解析回原值，不是合法 JSON 时保持字符串；联合分支里的同类位置和响应格式 schema 中的输出不做解析，保持字符串。空 schema 形式的 `additionalProperties: {}` 等同于 `true`。

**其他规则**：字符串 `const` 转为单元素 enum；同类标量 enum/const 可推断类型。任意未知关键字、布尔 schema、元组 schema、根位置上没有类型的 schema，以及有约束（如 `minLength`）却无法推断类型的 schema 仍不支持；联合类型仍需要具体或可推断的类型。OpenAI 的 strict JSON schema / strict 函数模式默认被拒绝，因为上游无法保证其语义；可通过下文的开关舍弃该要求。

## 工具

- 支持函数声明、代码执行、Google 搜索、Google 地图与 URL context。`parametersJsonSchema` 可替代 `parameters`，两者同时出现时报错。
- `NONE` 移除所有工具；`allowedFunctionNames` 过滤自定义函数。
- `ANY`、OpenAI 的 `required` 或指定工具、`VALIDATED` 在本地拒绝：私有上游没有经过验证的强制调用或验证解码字段。参考实现在这些模式下只是过滤工具，本项目不把过滤伪装成强制执行。
- Chat Completions 与 Responses 默认拒绝 `parallel_tool_calls: false`，因为上游无法保证只调用一次。
- 内置工具的模型限制与参考项目一致：图片模型只允许搜索；其他 Gemini 模型允许搜索、代码执行、地图与 URL context；其他模型系列允许搜索与代码执行。不兼容的内置工具在本地报错，而不是被静默移除。这些限制描述的是请求兼容性，不保证 Google 向某个账号开放对应能力。

### Google 搜索

- 同时接受 `googleSearch` 与 `google_search`；`searchTypes` 及其嵌套的 `webSearch` / `imageSearch` 也接受 snake_case。
- 重复的内置工具会去重；函数声明合并为一组，排在内置工具之后（与参考客户端一致）。
- 公开的 `timeRangeFilter`（`startTime` / `endTime` 字符串）与 `excludeDomains`（字符串列表）会校验格式，然后舍弃并记为忽略参数，搜索保持开启。其他未知的 googleSearch 字段仍报错。
- id 含 `image` 的模型把请求的网页/图片搜索合并为一个搜索工具；其他模型使用普通网页搜索。
- 带有工具的文本请求会附带浏览器当前的时区信息（独立调用编解码器时为 UTC）。捕获模板中的工具和位置信息不会泄漏到后续请求。
- RikkaHub 的 `toolConfig.includeServerSideToolInvocations` 布尔值会被接受，使自定义函数与内置工具混用时不在本地报错；但它要求的额外调用记录没有可验证的映射，因此记为忽略参数，不保证返回这些记录。
- 旧版 `googleSearchRetrieval.dynamicRetrievalConfig` 接受 `MODE_DYNAMIC` / `MODE_UNSPECIFIED` 与 [0,1] 范围内的阈值，然后映射为新版 Google 搜索；动态检索控制同样记为忽略参数。
- 这些转换只负责开启工具，是否执行由模型决定。私有响应中的引用与搜索来源元数据目前不解码。
- 请在 RikkaHub 与 SillyTavern 中使用 Google 提供商 / Google AI Studio 路线；Google Interactions 不支持。

<a id="search-models"></a>

## 搜索模型

以 `-search` 结尾的模型 id（不区分大小写，在解析 `model_aliases` 之后判断）表示“基础模型 + 默认开启 Google 搜索”，对应参考项目的 `default_tools`。后缀会在应用模型默认值、账号调度、配额统计和上游请求之前去掉，响应中的 `model` 也是基础模型 id（与别名的处理方式相同）。因此，本身 id 就以 `-search` 结尾的真实上游模型无法直接调用。

- **没有 tools**：文本模型加入 `{"googleSearch":{}}`；id 含 `image` 的模型加入网页加图片搜索。
- **有 tools 但没有函数声明**：追加 Google 搜索，已存在 googleSearch / googleSearchRetrieval 时不重复添加。
- **有函数声明**：上游不允许 Google 搜索与自定义函数同时使用。`search_model_drop_functions` 为 `true`（默认）时，舍弃函数声明、加入搜索，并把 `tools.functionDeclarations` 与非 NONE 的 `toolConfig.functionCallingConfig` 记为忽略参数；为 `false` 时保留调用方的工具不变，不加入搜索。
- `functionCallingConfig.mode: NONE` 仍会禁用包括搜索在内的所有工具。

不带后缀的 id 不会默认搜索，除非请求自己声明。模型列表（`/v1/models`、`/v1beta/models` 及其详情路由）会在每个支持 generateContent 的 Gemini、Gemma 和图片模型（不含 embedding 与 TTS 模型）之后追加 `<id>-search` 条目，`source` 为 `search_variant`；Gemini 列表的 displayName 追加 ` (Search)`。真实模型 id 不会被覆盖。管理控制台的模型页只显示保存的发现结果或备用配置。

Chat Completions 的 `web_search_options` 对所请求的模型应用同样的规则。`search_context_size`（low/medium/high）、`user_location`（`{"type":"approximate","approximate":{city,country,region,timezone}}`）与 `filters.allowed_domains` 会校验格式并记为忽略参数，没有经过验证的私有字段可映射。Responses 的 `web_search` / `web_search_preview` 工具（每个请求一个）会转换为这些选项，扁平的位置字段转换为 Chat 的嵌套格式；用 `tool_choice` 指定网页搜索仍不支持。由于不返回搜索来源，Responses 不输出 `web_search_call` 项。

## 模型别名

配置项 `model_aliases`（见 [配置参考](configuration.md#生成行为)）把客户端使用的名称映射到实际模型：

- 先用请求名整体匹配（可带 `models/` 前缀），找不到时去掉末尾的思考后缀再匹配。别名只替换一次，目标不会再按别名解析。
- 目标可以带思考后缀和 `-search`，例如 `{"fast": "gemini-4-argon(low)", "web": "gemini-3.8-flash-search"}`。请求名自带后缀时替换目标的后缀：`fast(high)` 按 `gemini-4-argon(high)` 处理。保存配置时会校验目标的模型名和后缀。
- 模型列表（`/v1/models`、`/v1beta/models`、Anthropic 格式及详情路由）在模型清单和 `-search` 条目之后列出别名：字段复制自目标条目，`displayName` 为别名，`source` 为 `alias`。只列出目标（去掉后缀后）在列表中的别名；与列表中 id 同名的别名替换该条目。键里带括号或斜杠的别名可以请求，但不列出。

<a id="optional-unsupported-parameter-dropping"></a>

## 可选：舍弃不支持的参数

`ignore_unsupported_parameters` 默认为 `false`。可通过以下任一方式开启：管理控制台「配置 → API 兼容性」、配置 PATCH、在 `config.json` 设置 `"ignore_unsupported_parameters": true` 后执行 `ais2api config reload`，或设置环境变量 `AIS2API_IGNORE_UNSUPPORTED_PARAMETERS=true`。它支持热更新，对之后各 API 的生成请求生效。关闭后恢复默认的拒绝策略；它不影响上文所述的非 strict schema 降级转换。

开启后，已知不支持的可选参数会在编码前移除，字段名（不含值）记录在 `generation_parameters_ignored` 中：

- **Chat**：strict 函数/JSON 标志、强制或指定的 `tool_choice`、`parallel_tool_calls: false`、`n > 1`、`store: true`、`seed`、`logit_bias`、`service_tier`，以及无法映射的 `none` 推理强度（与不支持 `XHIGH` 模型上的 `xhigh`）。其余工具与受支持的 schema 约束保留。
- **Gemini**：`candidateCount > 1`、`ANY` / `VALIDATED` 函数调用模式、`cachedContent`、不支持的音频输出/语音/路由/模型选择选项、不支持的内置工具选项、与模型不兼容的代码/地图/URL 工具，以及启用的已废弃 civic-integrity 过滤。受支持的工具、内容与历史保留。不支持的选项对象整体舍弃；会检查对象形状，但不会校验其内部字段。
- **Responses**：存储/后台/续接控制、额外的 include 数据、自动截断、service tier、摘要请求、无法映射的 `reasoning.effort`（`none` 与不支持 `XHIGH` 模型上的 `xhigh`）、并行限制、强制工具选择、strict 标志，以及已识别的不支持内置工具。请求仍只使用本次提交的完整历史同步执行，不保存响应。响应中的选项字段反映被移除的顶层控制和 strict 标志。
- **Anthropic Messages**：服务端工具、强制或指定的 `tool_choice`、`disable_parallel_tool_use`、strict 工具、`input_examples`、`allowed_callers`、`output_config.task_budget`、文档引用、`clear_thinking_20251015` 以外的 `context_management` 编辑，以及 `service_tier`、`container`、`mcp_servers`、`inference_geo`、`speed`、`fallbacks`、`diagnostics`。详见 [Anthropic Messages](#anthropic-messages)。
- **Schema**：在结构校验之后，逐个移除已知不支持的 JSON Schema 约束（如 `multipleOf`、`patternProperties`、元组前缀/contains/uniqueItems、条件/依赖/unevaluated 约束、content 注解、读写标志）。如果一个合法的可选 schema 完全无法表示（远程/递归引用、布尔/元组/多类型形式、根位置无类型），则移除整个根 schema：被移除的输出 schema 保留 application/json MIME 模式，被移除的函数 schema 保留函数名与描述。

被舍弃的能力不会被强制执行或模拟。未知的请求/schema 关键字、保留字段格式错误、缺少必填输入、定义冲突、无效引用、不支持的内容或文件附件、鉴权失败与资源超限仍会明确报错。这不是对任意上游 400 的捕获重试策略，不会新增不支持的接口，也不会静默丢弃对话内容。

## OpenAI Chat Completions

### 消息映射

- 标准的 user / assistant / system / developer / tool 消息映射为 Gemini contents 与系统提示。
- 支持文本、`image_url`（data URL 或公开 HTTPS 地址）以及 `input_audio`（wav/mp3）。音频与图片最终是否可用取决于所选模型。
- 开头连续的 system / developer 消息成为 `systemInstruction`；对话开始后出现的 system / developer 消息保留在原位置，转为不带标签的 user 消息。
- 连续的普通 user / assistant 消息不会合并；连续的 tool 结果合并为一条 user 消息，内含按顺序排列的 functionResponse 部件。
- 函数工具、`tool_choice`、JSON 响应格式、token/采样控制与 `reasoning_effort` 均会转换；模型名带[思考强度后缀](#思考强度后缀)时舍弃 `reasoning_effort`。只支持 `n = 1`。不支持的字段以 `invalid_argument` 失败，不会被当作隐含支持。
- 函数参数 JSON 必须是对象；非对象或字符串形式的工具结果包装为 `{"result": ...}`。

### 远程图片

远程图片只允许端口 443 上的公开 HTTPS 地址。加载器在每次重定向时校验所有解析出的地址，并把每个连接（包括代理隧道）固定到已校验的 IP，同时保留原主机名的 TLS 校验。它使用网关的 `proxy` 设置（包括 `AIS2API_PROXY`）；`HTTPS_PROXY`、`NO_PROXY` 等通用 curl 环境变量不影响这条路径。支持公网 IPv6；带作用域的、私有的和特殊用途的地址会被拒绝。协议适配器本身从不抓取 URL。

### 工具调用 ID 与签名

带签名的工具调用使用由客户端携带的 `call_gemini_` ID，内容为 base64url 编码的 JSON `[原始ID或null, 签名, nonce]`。没有上游 ID 的无签名调用使用同样的格式，签名为 null。归一化时会在原始 functionCall 上恢复原 ID（包括“没有 ID”）和签名；functionResponse 只获得原 ID。

- 客户端应把整个 ID 当作不透明文本保存；签名从不依赖服务端存储重建。
- 流式输出时，每个鉴权主体的响应注册表跨数据块分配递增的序号与索引；不同数据块中相同的无 ID 调用视为不同调用；重复的显式上游 ID 保持原索引。注册表只保存索引与函数元数据，不保存签名。单个响应最多登记 4096 个调用。

### 输出

- 输出包含 content、tool_calls、finish_reason 与 token usage；候选或输入级（`promptFeedback`）内容拦截均映射为 `finish_reason: "content_filter"`（详见 [输入反馈与内容拦截](#prompt-feedback)）。
- 为兼容客户端，消息和 delta 额外提供 `reasoning_content` 与 `thought_signature`。输入的 assistant 消息接受 `reasoning_content`、`thought_signature` 或其别名 `signature`。文本签名成为独立的空文本部件；函数签名保留在对应的 functionCall 上。这些扁平字段无法表示交错的原生部件。
- 富内容的 assistant 输出同时附带原生 Gemini 内容，以便精确往返；流式 delta 附带归一化后的原生数据块。原生内容与兼容字段同时提供时必须一致。
- 思考文本不会混入可见 content；图片和代码部件保留在原生扩展中。
- 完整的工具调用以完整的参数字符串输出，不会伪造部分参数片段。
- 请求 `stream_options.include_usage` 时，普通数据块的标准 usage 为 null，`[DONE]` 之前另有一个 choices 为空、带实际 usage 的数据块；未请求时省略标准 usage。流 ID 与 created 时间戳保持不变；中途失败会输出错误且不发送 `[DONE]`。以上遵循 [OpenAI 流式合同](https://developers.openai.com/api/reference/resources/chat/subresources/completions/streaming-events)。

## OpenAI Responses

`POST /v1/responses` 与 Chat Completions 共用鉴权、生成调度、上游编解码、媒体加载和取消路径。适配器先把 Responses 输入转换为 Chat 消息，再归一化为 Gemini 请求。使用示例与支持子集见 [Responses 说明](responses.md)。

- 接口是无状态的：客户端提交完整输入历史并保留函数 `call_id`。字符串输入、instructions、消息内容、函数调用与结果、扁平函数声明、兼容的采样/token/推理控制以及非 strict 文本格式都映射到现有编解码器。data URL 图片直接归一化；HTTPS 图片使用与 Chat 相同的受限公网媒体加载器。存储、后台任务、引用和其他内置工具明确报错。
- reasoning 与 message 输出项可以携带 `ais2api.gemini_content` 和兼容的文本签名。保留这些字段即可重放原生部件；由于 Responses 把推理、可见/原生内容和函数调用分到不同输出项，这种表示不保证原始的跨项部件交错顺序。函数调用 ID 与 Chat 使用同样的签名格式。参数完全相同的重复显式 ID 视为一次调用，参数冲突时报错；无 ID 的调用保留各自的序号。
- JSON 结果为带类型输出项和 Responses usage 的 Response 对象。命名 SSE 记录的 `event` 与 JSON 的 `type` 一致，带递增的 `sequence_number`；依次输出响应创建/进行中、输出项与内容部件生命周期、文本/推理/函数参数增量事件，最后是 completed 或 incomplete。token 用尽映射为 `incomplete_details.reason=max_output_tokens`，过滤（含输入级 `promptFeedback` 拦截）映射为 `content_filter`。中途失败输出 `response.failed`，已发送的内容不会重试。不追加 Chat 的 `[DONE]`。流状态受对象限额约束，超出则响应失败。以上遵循 [OpenAI Responses 事件参考](https://developers.openai.com/api/reference/resources/responses/streaming-events)。

## Anthropic Messages

`POST /v1/messages` 与其他接口共用鉴权、生成调度、上游编解码和取消路径。适配器在生成队列里把请求转换为原生 Gemini 请求体，再交给与 Gemini 接口相同的归一化（别名、思考默认值、schema 适配、Gemini 4 总预算与续接）。Claude Code 的接入方法见 [客户端接入](clients.md#claude-code)。

- 鉴权接受 `x-api-key` 或 `Authorization: Bearer`。`anthropic-version`、`anthropic-beta` 请求头接受并忽略；查询参数（如 Claude Code 的 `?beta=true`）不影响路由。
- 接口无状态，客户端每次提交完整历史。

### 请求映射

| Anthropic | Gemini |
|---|---|
| `model`、`max_tokens`（必填，正整数） | 模型 id、`maxOutputTokens` |
| `system`（字符串或 text 块） | `systemInstruction` |
| `temperature`、`top_p`、`top_k`、`stop_sequences` | `temperature`、`topP`、`topK`、`stopSequences` |
| `thinking`：`enabled`、`adaptive` | 返回思考块。`display` 为默认的 `summarized` 时 `includeThoughts: true`；为 `omitted` 或 `updates` 时不返回思考文本 |
| `thinking`：`disabled`、`between_tools` 或省略 | `includeThoughts: false` |
| `output_config.effort`：`low`、`medium`、`high`、`xhigh`、`max` | `thinkingLevel`：`LOW`、`MEDIUM`、`HIGH`；`xhigh` 与 `max` 在 `gemini-4-hydrogen*` / `gemini-4-neon*` 上为 `XHIGH`，其他模型为 `HIGH`；未提供时按模型默认等级；模型名带思考强度后缀时以后缀为准 |
| `output_config.format` 或 `output_format`（`json_schema`） | `responseMimeType: application/json` 与 `responseSchema` |
| `tools`：自定义工具（`name`、`description`、`input_schema`） | `functionDeclarations`，`input_schema` 经过 [JSON Schema](#json-schema) 适配 |
| `tool_choice`：`auto`、`none` | 默认、`NONE` |

- `thinking.budget_tokens` 与 Gemini 的 `thinkingBudget` 一样没有已验证的上游字段，被忽略并记录。任何设置都不会关闭模型本身的推理。
- `defer_loading` 的工具照常声明给上游；`eager_input_streaming` 不改变行为。
- `metadata` 与各处的 `cache_control` 是提示，接受并忽略。

内容块：

- user 侧：
  - `text` → 文本；
  - `image`（只支持 base64）→ `inlineData`；
  - `document`：base64 PDF → `inlineData`，`text` 来源 → 文本，`content` 来源按顺序展开；`title`、`context` 变为文本前缀；
  - `tool_result` → `functionResponse`：函数名取自历史中配对的 `tool_use`，找不到时报 400；`is_error` 时包装为 `{"error": ...}`，否则为 `{"result": ...}`；结果里的图片和文档作为相邻部件发送；`tool_reference` 变为一行文本。
- assistant 侧：`text` → 文本；`thinking` → 思考部件加签名部件；`redacted_thinking` → 签名部件；`tool_use` → `functionCall`。
- URL 或 Files API 来源的图片和文档、`search_result` 块、服务端工具产生的块报 400。

对话中的 `role: "system"` 消息（Claude Code 会发送）：

- 文本并入相邻的 user 内容：前一条是 user 时追加在它末尾，否则并入下一条 user 消息、排在它的 `tool_result` 之后，保证函数调用之后紧跟函数结果。
- `tool_addition`、`tool_removal` 按顺序增删工具声明；`output_config.effort` 覆盖顶层设置，以最后一条为准。

`context_management` 支持 `clear_thinking_20251015`：`keep: "all"` 不做改动；`keep: {"type": "thinking_turns", "value": N}`（省略时为 1）只保留最近 N 个含思考的 assistant 轮次中的思考与签名。

不支持的字段：服务端工具（`web_search_*`、`web_fetch_*`、`code_execution_*`、`bash_*`、`text_editor_*`、`computer_*`、`memory_*` 等）、`tool_choice` 的 `any` 与 `tool`、`disable_parallel_tool_use`、strict 工具、`input_examples`、`allowed_callers`、`output_config.task_budget`、文档引用、其他 `context_management` 编辑，以及 `mcp_servers`、`container`、`service_tier` 等顶层选项。默认报 400，开启 [`ignore_unsupported_parameters`](#optional-unsupported-parameter-dropping) 时舍弃并记录。其他未知字段始终报 400。

### 签名

- 函数调用签名沿用 [`call_gemini_` 工具调用 ID](#工具调用-id-与签名)。
- 思考签名加上 `ais2api.gemini.` 前缀返回，回传时只采用带这个前缀的签名。官方 Claude 或其他来源的签名不发给上游，字段名记录在 `generation_parameters_ignored`，所以从官方 Claude 切换过来的会话也能继续。
- 文本部件上的签名：
  - 有尚未签名、仍然打开的 thinking 块时放在它上面；
  - 还没有任何可见块、且客户端开启了思考时，新建一个空 thinking 块携带它；
  - 否则舍弃。Gemini 在可见文本之后才发送文本回答的签名，放在末尾会让 thinking 块成为最后一个块，而 Claude Code 等客户端把最后一个块当作回答。这类签名结束本轮，Gemini 不会校验。
- 不伪造签名。官方 Claude 会话里的 `tool_use`（`toolu_` ID）没有 Gemini 签名；Gemini 3 会校验当前轮次中函数调用的签名，所以在一轮工具调用的中途切换过来时上游可能拒绝，从新的用户消息开始即可。

### 输出

- 非流式返回 message 对象：`id`（`msg_` 开头，与请求记录相同）、`content`、`stop_reason`、`stop_sequence: null`、`usage`。
- 部件按顺序转换：思考 → `thinking` 块，可见文本 → `text` 块，函数调用 → `tool_use` 块。图片、代码执行等没有对应块的部件被丢弃，数量记录在 `anthropic_parts_dropped` 日志。
- `stop_reason`：有工具调用为 `tool_use`；`MAX_TOKENS` 为 `max_tokens`；安全、复述及输入级 `promptFeedback` 内容拦截为 `refusal`；其他为 `end_turn`。
- `usage`：`input_tokens` 为输入减去缓存读取，`cache_read_input_tokens` 为缓存读取，`cache_creation_input_tokens` 为 0，`output_tokens` 含思考。
- 流式输出命名 SSE 事件，`event` 与 JSON 的 `type` 一致：
  - `message_start`；
  - 每个块的 `content_block_start`、增量（`text_delta`、`thinking_delta`、`signature_delta`；`tool_use` 先发空 `input`，再用一个 `input_json_delta` 发完整参数）和 `content_block_stop`；
  - `message_delta`（`stop_reason` 与最终 usage）；
  - `message_stop`。
  - 中途失败输出 `event: error`。同一组上游数据块的流式结果与非流式结果一致，由测试覆盖。
- 错误体为 `{"type":"error","error":{"type":...,"message":...}}`。`error.type` 按状态码映射：400 `invalid_request_error`、401 `authentication_error`、402 `billing_error`、403 `permission_error`、404 `not_found_error`、413 `request_too_large`、429 `rate_limit_error`、503 与 529 `overloaded_error`、504 `timeout_error`，其他为 `api_error`。非流式部分结果（`ais2api.partial_response`）的 `stop_reason` 为 null。

### count_tokens

`POST /v1/messages/count_tokens` 接受同样的请求体（不需要 `max_tokens`），经过同样的转换和校验后在本地计数，返回 `{"input_tokens": N}`。它不进入生成队列，不访问上游，不写请求记录，在单独的线程上计算。

- 文本、函数调用参数、函数结果和工具声明（序列化为 JSON）用内嵌的 Gemma 4 分词器计数。Gemma 4 与 Gemini 使用同一套分词器，Google 的 `google-genai` SDK 也用它在本地给 Gemini 模型计数；本项目的实现与 Hugging Face `tokenizers` 的结果完全一致。来源见 [third_party/gemma4-tokenizer](../third_party/gemma4-tokenizer/README.md)。
- 媒体按 Gemini 3 默认分辨率估算：每张图片 1120，PDF 每页 560（页数取 PDF 中未压缩的页面对象数，数不出时按 1 页），其他媒体 258。
- 结果是估算值：不包含上游为对话格式加入的模板 token，与上游返回的 `promptTokenCount` 会有差异。

### 模型列表

请求带 `anthropic-version` 头时，`GET /v1/models` 与 `/v1/models/{id}` 按 Anthropic 格式返回：`data` 中每项为 `{"type":"model","id":...,"display_name":...,"created_at":...}`，上游提供限额时附 `max_input_tokens` 与 `max_tokens`；外层带 `has_more: false`、`first_id`、`last_id`。不带这个头时仍是 OpenAI 格式。两种格式都包含 [模型别名](#模型别名)。

## ais2api 扩展（版本 1）

扩展的 schema 为 [protocol-extensions.schema.json](../schemas/protocol-extensions.schema.json)。合同以外的任何扩展名都会被拒绝。

### 请求扩展

OpenAI 标准字段无法表达的能力在请求根部提供：

```json
{
  "ais2api": {
    "gemini": {
      "generationConfig": {"responseModalities": ["TEXT", "IMAGE"]},
      "tools": [{"googleSearch": {}}]
    }
  }
}
```

允许的 gemini 键为 `generationConfig`、`tools`、`toolConfig`、`safetySettings` 与 `systemInstruction`。已经通过标准字段提供的字段再次出现会报错，即使值相同；`generationConfig` 只有在子键互不重叠时才允许合并。

### 原生内容往返

assistant 消息可以通过 `message.ais2api.gemini_content` 往返原生内容：

```json
{
  "role": "assistant",
  "content": "answer",
  "ais2api": {
    "gemini_content": {"role": "model", "parts": [{"text": "answer", "thoughtSignature": "opaque-signature"}]}
  }
}
```

- 与该信封同时提供的标准可见文本和 tool_calls 必须与之一致；原生图片、思考和签名以信封为准。
- 对于编码过的调用，输出信封携带与标准 `tool_calls` 相同的客户端 `functionCall.id`；归一化时恢复原 ID 或“没有 ID”。该替换只作用于扩展的副本，其他原生字段、部件顺序和各部件的原始签名保持不变。因此把生成的标准字段与原生信封一起回传，可以通过严格的 ID/名称/参数一致性检查。
- 仅支持 assistant 消息。客户端应把原生扩展数据当作不透明数据保存，不要伪造或编辑签名。

### 流式扩展

OpenAI 流式数据块在 `choices[].delta.ais2api.gemini_delta` 中携带完整的归一化 Gemini 数据块。编码过的函数调用在该扩展副本中使用与标准 delta 相同的客户端 ID，原 ID 与签名在请求归一化时恢复。没有 choice 的纯元数据块把 `ais2api.gemini_delta` 放在根部。兼容的 `reasoning_content` / `thought_signature` 位于各个 delta 上，精确的原生部件顺序保留在扩展中。

## 流式解析与聚合

- 上游帧格式为可选的 `)]}'` XSSI 前缀，后接外层数组，内含若干批响应数据块数组。有界解析器每解析出一个深度为 3 的数据块就输出并丢弃其字节，然后才读取下一个。
- 网络分块位置、UTF-8 码元、JSON 转义以及包含括号的字符串可以出现在任何位置。无效前缀、无效的数据块 JSON/UTF-8、嵌套过深、数据块过大、外层分隔符错误以及末尾截断都会明确失败。解析器只缓存当前数据块和两个字节的外层状态，不缓存完整响应；只有外层数组完整闭合，`complete()` 与 `finish()` 才算成功。流中途以深度为 2 的 `[code, "message", details?]` 形态出现的 HTTP 200 RPC 状态尾帧由同一有界解析器实时捕获并交由传输层立即分类抛出，无需等待 EOF。
- 聚合按序列化后的字节数设限。思考标志相同的相邻普通文本部件可以拼接；带签名的部件和其他原生载荷保持独立。聚合器按最新 usage 快照替换；续接流程在送入聚合器前，已把已结束轮次的用量与当前轮最新快照相加。大小检查失败时保留之前的聚合结果不变。内容判定忽略响应 ID、usage 和仅含 finish 的元数据，从而区分元数据与第一个可见内容或模型动作。
- 结束原因覆盖全部已知上游代码（含 `18` → `MISSING_THOUGHT_SIGNATURE`、`19` → `MALFORMED_RESPONSE`）。OpenAI 把 token 用尽映射为 `length`，安全/复述及输入级 `promptFeedback` 拦截映射为 `content_filter`，函数调用完成映射为 `tool_calls`，其他完成映射为 `stop`。内部归一结果中 `candidatesTokenCount` 包含可见输出与思考 token，`thoughtsTokenCount` 单独提供；原生 Gemini 响应按官方口径输出，`candidatesTokenCount` 不含思考 token，为 0 的 `thoughtsTokenCount` 与 `cachedContentTokenCount` 省略。上游结束码按公开 proto 的 `FinishReason` 编号解码：`0` 为 `FINISH_REASON_UNSPECIFIED`，未知正整数（`>= 20`）兜底映射为 `OTHER` 并在 `upstream_fields_ignored` 中记录 `candidate[1]`，负数或非法值记录 `candidate[1]` 且不产生有效 `finishReason`。OpenAI 输出 `reasoning_tokens` 与 `cached_tokens` 明细。HTTP/gRPC 错误分类与重试由运行时和传输层负责，不在编解码器内。

## HTTP 细节

鉴权方案与 JSON 媒体类型不区分大小写，并按精确的词边界比较；支持带 charset 参数的 `application/json`，拒绝 `application/jsonp`。

生成失败时，流式接口保留已经送出的内容，并沿用现有错误事件；不会补发成功完成标记。非流式如果已有内容，在原 HTTP 错误体的 `ais2api.partial_response` 中附带对应接口的部分结果：Gemini 不带正常 `finishReason`，Chat 的 `finish_reason` 为 null，Responses 为 `status=failed` 且输出项为 `incomplete`，Anthropic 的 `stop_reason` 为 null。保留原错误状态和原因，未收到内容时不提供该扩展。聚合内容受 `object_bytes` 限制，适配后的错误体还包含相应协议的包装与内容副本；不缓存无界的上游响应。客户端需要主动读取这个错误扩展，部分 SDK 会直接抛出异常而不显示正文。

### 非流式保活

反向代理常会切断一分钟没有数据的响应，而一次较长的非流式生成很容易等这么久。`nonstream_keepalive_seconds` 默认为 0（关闭），可设为 1–120（推荐 10），支持热更新，也可用环境变量 `AIS2API_NONSTREAM_KEEPALIVE_SECONDS` 设置。它对 Chat Completions、Responses、Anthropic Messages 和 Gemini `generateContent` 的非流式请求生效：

- 在设定秒数内完成的请求与关闭时完全相同，响应带 `Content-Length` 和真实状态码。
- 超过设定秒数仍未完成时，先发送 200 响应头（`application/json; charset=utf-8`、`Cache-Control: no-store`、`X-Accel-Buffering: no`，chunked 传输）和一个换行，之后每隔设定秒数再写一个换行，完成后写入 JSON 正文。JSON 允许前导空白，标准 JSON 解析器可以直接读取。
- 响应头发出后才出错时，正文是对应接口的错误对象，已有内容时同样附带 `ais2api.partial_response`。客户端需要检查正文是否为错误。请求记录和 `http_request` 日志保存真实的错误状态码。
- 客户端断开时取消生成，与不开保活时相同。
- 流式请求不受影响，仍在上游第一个数据块到达后才发送响应头。

### 请求用量与参考费用

通过生成鉴权的 Chat Completions、Responses、Anthropic Messages、Gemini 调用各有一个持久请求记录（`count_tokens` 不生成记录）。参数拒绝、排队失败、取消与流式中断同样记录结果，内部重试归入同一请求的尝试列表。生成完成与 HTTP 传输完成分别记录，两者结束后在同一事务中写终态与累计；服务启动时把遗留未完成记录标为中断。鉴权前拒绝、管理和健康检查不写入请求历史。

每次执行只采用最新用量快照，失败重试与自动续接各自记录为一轮，可确认用量只归集一次。原始输入量 `initial_prompt_tokens` 与累计消费分开保存；例如两轮输入 44976 和 77744、输出 32768 和 11955，对外累计输入为 122720、输出为 44723，总量为 167443，而原始输入仍为 44976。此处消费本项目解码器的归一结果：`promptTokenCount` 包含缓存输入，`candidatesTokenCount` 已包含 `thoughtsTokenCount`。计价把非缓存输入、缓存读取、可见输出和思考分列，思考按输出单价计费且不会再次增加总输出。未知消耗保留未完整状态；失败不自动等于零消耗。尚未进入任何上游尝试的拒绝请求可确认费用为零。

价格取自 Google 官方价格页 Standard 付费档的文本 token 单价（输入、含思考的输出、缓存读取），按解析别名和 search 后缀后的真实模型精确匹配；页面上公布的调价（如“through … / starting …”）按请求时的 UTC 日期选用对应价格。音频、图片输出、按次搜索、存储等其他维度不在目录中。单价以皮美元/token、金额以纳美元保存，每个分项四舍五入到纳美元再相加；上下文阶梯按单次尝试的完整输入量判断。执行时选定的来源、获取时间、单价和金额随请求保存，后续更新不改写历史费用。需要独立计费的搜索、非文本模态或其他无法可靠还原的维度保持未完整计价；估算不是实际账单。

主请求数归属最终执行账号，已确认用量按各尝试的执行账号归集。完整费用字段只计全部尝试均完整计价的请求；已知小计另行纳入所有已确认尝试的金额，并按实际尝试账号归集，所以账号用量行可能有消耗而没有最终归属请求。`PROHIBITED_CONTENT` 等候选级内容拦截与输入级 `promptFeedback` 拦截均属于生成失败（`status: "failed"`、`error: "content_filter"`），不触发重试也不冷却账号，传输完成和收到上游终态不改变失败分类；已返回的正文与可确认用量仍保留。Chat Completions 使用 `content_filter`，Gemini 保留原始 `finishReason` / `promptFeedback`（无候选时省略 `candidates`），Responses 使用 `incomplete` / `response.incomplete`（`reason: "content_filter"`），Anthropic Messages 使用 `stop_reason: "refusal"`。明细到期后保留累计，旧统计单列原口径，详见[管理 API](management-api.md#请求记录与估算费用)。

## 验证范围

Catch2 协议测试使用独立编写的合成样例，覆盖任意字节边界、格式错误或截断的流、各类上限、带类型的函数值、逐部件签名、schema 递归、请求模板替换、扩展冲突、多消息工具以及 OpenAI 原生往返。回归用例还覆盖跨数据块的相同无 ID 调用、显式 ID 的索引稳定、有/无签名调用不会错绑签名，以及生成的标准/原生工具消息一起回传时的严格冲突检查。

Anthropic 适配器的测试覆盖 Claude Code 默认请求的转换、签名与工具往返、外来签名、`clear_thinking`、对话中的 system 消息与工具增删、SSE 事件顺序及其与非流式结果的一致性、错误类型和 `count_tokens`；分词器测试对照 Hugging Face `tokenizers` 的计数。隐藏用例 `[.agent-server]` 用脚本化的合成后端启动服务，供真实客户端（如 Claude Code）在没有账号的情况下做端到端检查。

这些是协议与适配器测试，不能证明某个已登录的真实上游模型支持每项能力。真实浏览器与平台的验收结果另见 [验证记录](validation.md)。
