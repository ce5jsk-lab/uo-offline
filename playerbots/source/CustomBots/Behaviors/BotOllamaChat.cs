// =========================================================================
// BotOllamaChat.cs — real, in-world answers from a local Ollama model.
//
// The canned responder (BotSpeechResponder) already covers the 1999
// surface: a name gets "yeah?", a question gets a shrug, and that is the
// right answer most of the time. What it cannot do is hold a conversation
// — ask Tobias what the dungeon was like and "dunno" is all you get.
//
// This hands those lines to a model running on the same PC through
// Ollama's HTTP API (http://localhost:11434/api/chat). It is deliberately
// a LAYER, not a replacement:
//
//   - The responder decides. Trading, haggling, WTB/WTS, party invites,
//     LFG, shop talk and every other system command are matched first and
//     never reach this file. Only real talk does.
//   - Only a real player's speech is ever sent. Bots talking to bots (or
//     to themselves) stay on the canned corpus, so there is no echo loop
//     and no bill for ambient chatter.
//   - When Ollama is off, not installed, out of memory or slow, the reply
//     silently falls back to the same canned line the responder would have
//     used. A missing model never breaks a conversation and never crashes
//     the shard.
//
// Threading: ModernUO runs the whole world on one thread. Speech arrives
// on it, the HTTP call does not belong there (a 12B model takes seconds),
// so the request goes out with async/await and its result comes back
// through Core.LoopContext, the engine's own main-thread queue. Nothing in
// this file touches a Mobile off the world thread — the prompt is built on
// it, the queue runs on it, and Server/EventLoopTasks.cs guarantees the
// rest. Core.Now is the game clock and is only read there too.
//
// Settings live in Distribution/Data/OllamaChat/config.json (written with
// defaults on first start). Environment variables override it for a quick
// try: UO_OLLAMA_ENABLED, UO_OLLAMA_ENDPOINT, UO_OLLAMA_MODEL,
// UO_OLLAMA_TIMEOUT, UO_OLLAMA_THINK.
//
// Thinking models: gemma4:12b and its kind reason in message.thinking and,
// when the token budget runs out before the answer starts, hand back
// message.content as "" — a silent canned reply. So every request carries
// "think": false (config key "think"), and a model that rejects the field
// outright (HTTP 400 "does not support thinking") is asked once more without
// it and remembered for the rest of the session.
//
//   [OllamaChat           — status: on/off, endpoint, model, counters
//   [OllamaChat on|off    — toggle at runtime (this session only)
//   [OllamaChat reload    — re-read config.json, no restart
//   [OllamaChat test <x>  — one request, answer printed to you and console
// =========================================================================

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Server;
using Server.Commands;
using Server.Mobiles;

namespace Server.CustomBots
{
    public static class BotOllamaChat
    {
        // ---- defaults ---------------------------------------------------
        private const string DefaultEndpoint = "http://localhost:11434/api/chat";
        private const string DefaultModel    = "gemma4:12b";
        private const string ConfigDir       = "OllamaChat";   // under Data/
        private const string ConfigFile      = "config.json";

        // Nothing longer than this is a chat line, it is a macro or a paste.
        private const int MaxInputChars = 400;
        private const int MaxHistoryTurns = 8;      // 4 exchanges
        private static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(10);

        // ---- settings, from config.json / env ---------------------------
        private static bool _enabled = true;
        private static string _endpoint = DefaultEndpoint;
        private static string _model = DefaultModel;
        private static int _timeoutSeconds = 15;
        private static int _range = 10;
        private static double _minSecondsPerBot = 10.0;
        private static int _maxConcurrent = 2;
        private static double _minSecondsBetweenCalls = 1.5;
        private static int _maxCallsPerMinute = 12;
        private static int _maxReplyChars = 240;
        private static double _temperature = 0.8;
        private static int _numPredict = 200;
        private static bool _think = false;
        private static string _keepAlive = "10m";
        private static bool _logToConsole = true;

        private static string _configPath;
        private static bool _loaded;
        private static HttpClient _http;

        // ---- shared with the request threads ---------------------------
        // Models that answered HTTP 400 to "think" once. The field is left
        // out for them from then on, so nobody pays that round trip twice.
        // Keyed by model name because [OllamaChat reload can change it.
        private static readonly ConcurrentDictionary<string, byte> _noThinkModels =
            new(StringComparer.OrdinalIgnoreCase);

        // ---- runtime state — MAIN THREAD ONLY ---------------------------
        private static readonly Dictionary<Serial, DateTime> _lastAskAt = new();
        private static readonly Dictionary<Serial, DateTime> _historyAt = new();
        private static readonly Dictionary<Serial, Serial> _historySpeaker = new();
        private static readonly Dictionary<Serial, List<Turn>> _history = new();
        private static readonly HashSet<Serial> _busy = new();
        private static readonly Queue<DateTime> _recentCalls = new();
        private static int _inFlight;
        private static DateTime _nextCallAt = DateTime.MinValue;
        private static DateTime _downUntil = DateTime.MinValue;

        // ---- counters (for [OllamaChat) ---------------------------------
        private static int _asked;
        private static int _answered;
        private static int _fellBack;
        private static int _skipped;
        private static string _lastProblem = "";
        private static DateTime _lastProblemAt = DateTime.MinValue;

        private readonly struct Turn
        {
            public readonly bool FromBot;
            public readonly string Text;

            public Turn(bool fromBot, string text)
            {
                FromBot = fromBot;
                Text = text;
            }
        }

        // What one /api/chat exchange came back with, already read out: the
        // text to say (null when the answer carried none), the reason when
        // there is none, and how long to stay quiet when the problem is the
        // server rather than the sentence.
        private sealed class ChatReply
        {
            public string Text;          // message.content; "" when blank
            public string Problem;       // null when Text is usable
            public int CoolDownSeconds;
        }

        // -------------------------------------------------------------------
        // Configure — called by ModernUO at startup (see AssemblyHandler).
        // -------------------------------------------------------------------
        public static void Configure()
        {
            Load();
            CommandSystem.Register("OllamaChat", AccessLevel.GameMaster, OnCommand);
        }

        // -------------------------------------------------------------------
        // Load — config file first, environment second, defaults under both.
        // Writes the file with defaults when it is missing, so the first
        // start after the update leaves the knobs sitting there to edit.
        // -------------------------------------------------------------------
        public static void Load()
        {
            ResetToDefaults();

            try
            {
                var dir = Path.Combine(Core.BaseDirectory, "Data", ConfigDir);
                _configPath = Path.Combine(dir, ConfigFile);

                if (!File.Exists(_configPath))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(_configPath, DefaultConfigText);
                    Console.WriteLine($"[ollama] wrote default config to {_configPath}");
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    _enabled = Bool(root, "enabled", _enabled);
                    _endpoint = Str(root, "endpoint", _endpoint);
                    _model = Str(root, "model", _model);
                    _timeoutSeconds = Int(root, "timeoutSeconds", _timeoutSeconds);
                    _range = Int(root, "range", _range);
                    _minSecondsPerBot = Num(root, "minSecondsPerBot", _minSecondsPerBot);
                    _maxConcurrent = Int(root, "maxConcurrentRequests", _maxConcurrent);
                    _minSecondsBetweenCalls = Num(root, "minSecondsBetweenCalls", _minSecondsBetweenCalls);
                    _maxCallsPerMinute = Int(root, "maxCallsPerMinute", _maxCallsPerMinute);
                    _maxReplyChars = Int(root, "maxReplyChars", _maxReplyChars);
                    _temperature = Num(root, "temperature", _temperature);
                    _numPredict = Int(root, "numPredict", _numPredict);
                    _think = Bool(root, "think", _think);
                    _keepAlive = Str(root, "keepAlive", _keepAlive);
                    _logToConsole = Bool(root, "logToConsole", _logToConsole);
                }
            }
            catch (Exception ex)
            {
                // A broken config must not stop the shard; the defaults are
                // already in place and only this feature is affected.
                Console.WriteLine($"[ollama] could not read config ({ex.Message}) — using defaults");
            }

            // Environment wins over the file: handy for a one-off test
            // without editing anything on disk.
            _enabled = EnvBool("UO_OLLAMA_ENABLED", _enabled);
            _endpoint = EnvStr("UO_OLLAMA_ENDPOINT", _endpoint);
            _model = EnvStr("UO_OLLAMA_MODEL", _model);
            _timeoutSeconds = EnvInt("UO_OLLAMA_TIMEOUT", _timeoutSeconds);
            _think = EnvBool("UO_OLLAMA_THINK", _think);

            // Clamp to values that cannot hurt the server.
            _timeoutSeconds = Math.Clamp(_timeoutSeconds, 2, 120);
            _range = Math.Clamp(_range, 1, 12);
            _minSecondsPerBot = Math.Clamp(_minSecondsPerBot, 0, 600);
            _maxConcurrent = Math.Clamp(_maxConcurrent, 1, 8);
            _minSecondsBetweenCalls = Math.Clamp(_minSecondsBetweenCalls, 0, 60);
            _maxCallsPerMinute = Math.Clamp(_maxCallsPerMinute, 1, 120);
            _maxReplyChars = Math.Clamp(_maxReplyChars, 40, 500);
            _temperature = Math.Clamp(_temperature, 0.0, 2.0);
            _numPredict = Math.Clamp(_numPredict, 16, 512);
            if (string.IsNullOrWhiteSpace(_endpoint))
            {
                _endpoint = DefaultEndpoint;
            }
            if (string.IsNullOrWhiteSpace(_model))
            {
                _model = DefaultModel;
            }

            // Rebuild the client: Timeout is fixed per instance.
            try
            {
                _http?.Dispose();
            }
            catch (Exception)
            {
                // Disposing a client that is mid-request is harmless here.
            }

            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(_timeoutSeconds) };
            _downUntil = DateTime.MinValue;

            _loaded = true;
            Console.WriteLine(
                $"[ollama] {( _enabled ? "on" : "off" )} · {_endpoint} · model {_model} · " +
                $"timeout {_timeoutSeconds}s · config {_configPath}");
        }

        private static void ResetToDefaults()
        {
            _enabled = true;
            _endpoint = DefaultEndpoint;
            _model = DefaultModel;
            _timeoutSeconds = 15;
            _range = 10;
            _minSecondsPerBot = 10.0;
            _maxConcurrent = 2;
            _minSecondsBetweenCalls = 1.5;
            _maxCallsPerMinute = 12;
            _maxReplyChars = 240;
            _temperature = 0.8;
            _numPredict = 200;
            _think = false;
            _keepAlive = "10m";
            _logToConsole = true;
        }

        // -------------------------------------------------------------------
        // TryReply — the one entry point the responder calls.
        //
        // Returns true when this bot is going to answer: the utterance is
        // claimed (the rest of the room stays quiet), the cooldowns are set
        // and a request is in flight. Returns false for every reason to let
        // the old canned path handle it.
        // -------------------------------------------------------------------
        public static bool TryReply(
            PlayerBot bot, Mobile speaker, string speech, string lower, int dist, string fallbackCategory)
        {
            if (!_enabled || bot == null || speaker == null || string.IsNullOrWhiteSpace(speech))
            {
                return false;
            }

            if (!_loaded)
            {
                Load();
            }

            // Same world-state rules the canned replies use: a dead, hidden,
            // logging-out or fighting bot has nothing to chat about.
            if (bot.Deleted || !bot.Alive || bot.Hidden || bot.LoggingOut ||
                bot.Combatant != null || bot.Map == null || bot.Map != speaker.Map)
            {
                return false;
            }

            if (dist > _range || speech.Length > MaxInputChars)
            {
                return false;
            }

            // Ollama was unreachable a moment ago; don't make every player
            // wait 15s to find out again.
            if (Core.Now < _downUntil)
            {
                return false;
            }

            if (BotSpeechResponder.Claimed(speaker, lower))
            {
                return false;
            }

            if (!TakeSlot(bot))
            {
                return false;
            }

            // Everything the request needs is read HERE, on the world
            // thread, and copied into plain strings/values: the background
            // continuation never touches a Mobile.
            var system = BuildSystemPrompt(bot, speaker);
            var turns = SnapshotHistory(bot, speaker);
            var botName = bot.Name;
            var speakerName = speaker.Name;

            // Claim before going async so a second bot doesn't also answer,
            // and so the canned guard covers the seconds the model takes.
            BotSpeechResponder.Claim(speaker, lower);
            BotSpeechResponder.SetCooldown(
                bot, TimeSpan.FromSeconds(8.0 + Utility.RandomDouble() * 6.0));

            _asked++;
            _ = AskAsync(bot, speaker, speech.Trim(), system, turns,
                botName, speakerName, fallbackCategory);
            return true;
        }

        // -------------------------------------------------------------------
        // BeyondShortGreeting — how much has to follow a hello before the
        // model is worth waking for.
        //
        // English gets a character count because a 1999 hello was typed
        // out long ("hi m8 hows it going then"). Korean packs the same
        // meaning into a fraction of the characters — "여기서 뭐해?" is
        // seven and a complete question — so a threshold tuned for English
        // would answer every Korean sentence with a canned "hi" and never
        // send one to the model. Korean is judged by the line instead: a
        // hello, or a hello plus one of its polite endings, and nothing
        // more. See BotKorean.BeyondGreeting.
        // -------------------------------------------------------------------
        public static bool BeyondShortGreeting(string lower) =>
            BotKorean.HasHangul(lower)
                ? BotKorean.BeyondGreeting(lower)
                : lower.Length > 24;

        // -------------------------------------------------------------------
        // TakeSlot — every reason to refuse is counted, so [OllamaChat can
        // say why a bot answered with a shrug instead of the model.
        // -------------------------------------------------------------------
        private static bool TakeSlot(PlayerBot bot)
        {
            var serial = bot.Serial;
            var now = Core.Now;

            if (_busy.Contains(serial))
            {
                // Still thinking about the last thing this player said.
                _skipped++;
                return false;
            }

            if (_lastAskAt.TryGetValue(serial, out var last) &&
                now - last < TimeSpan.FromSeconds(_minSecondsPerBot))
            {
                _skipped++;
                return false;
            }

            if (_inFlight >= _maxConcurrent || now < _nextCallAt)
            {
                _skipped++;
                return false;
            }

            // Rolling one-minute budget: a bank full of players talking at
            // once degrades into canned lines instead of a queue of
            // half-minute waits.
            while (_recentCalls.Count > 0 && now - _recentCalls.Peek() > TimeSpan.FromMinutes(1))
            {
                _recentCalls.Dequeue();
            }
            if (_recentCalls.Count >= _maxCallsPerMinute)
            {
                _skipped++;
                return false;
            }

            _busy.Add(serial);
            _lastAskAt[serial] = now;
            _recentCalls.Enqueue(now);
            _nextCallAt = now + TimeSpan.FromSeconds(_minSecondsBetweenCalls);
            _inFlight++;

            PruneState();
            return true;
        }

        // Dictionaries here are keyed by bot serial and live for the whole
        // session; a shard respawns thousands of bots, so what is not
        // cleared would grow without bound.
        private static void PruneState()
        {
            if (_lastAskAt.Count <= 4000)
            {
                return;
            }

            _lastAskAt.Clear();
            _history.Clear();
            _historyAt.Clear();
            _historySpeaker.Clear();
            _busy.Clear();
        }

        // -------------------------------------------------------------------
        // Conversation memory — a few turns, and only with the same player:
        // two people talking to one bot in the same minute should not turn
        // into one confused conversation.
        // -------------------------------------------------------------------
        private static List<Turn> SnapshotHistory(PlayerBot bot, Mobile speaker)
        {
            var serial = bot.Serial;

            if (!_history.TryGetValue(serial, out var list) || list.Count == 0)
            {
                return null;
            }

            if (!_historySpeaker.TryGetValue(serial, out var who) || who != speaker.Serial)
            {
                list.Clear();
                return null;
            }

            if (_historyAt.TryGetValue(serial, out var at) && Core.Now - at > HistoryWindow)
            {
                list.Clear();
                return null;
            }

            // A copy: the request runs off-thread while the world keeps moving.
            return new List<Turn>(list);
        }

        private static void Remember(PlayerBot bot, Mobile speaker, string playerLine, string botLine)
        {
            if (bot == null || speaker == null || string.IsNullOrEmpty(botLine))
            {
                return;
            }

            var serial = bot.Serial;

            if (!_historySpeaker.TryGetValue(serial, out var who) || who != speaker.Serial)
            {
                _historySpeaker[serial] = speaker.Serial;
                if (_history.TryGetValue(serial, out var old))
                {
                    old.Clear();
                }
            }

            if (!_history.TryGetValue(serial, out var list))
            {
                list = new List<Turn>(MaxHistoryTurns);
                _history[serial] = list;
            }

            list.Add(new Turn(false, Clip(playerLine, 200)));
            list.Add(new Turn(true, Clip(botLine, 200)));

            while (list.Count > MaxHistoryTurns)
            {
                list.RemoveAt(0);
            }

            _historyAt[serial] = Core.Now;
        }

        // -------------------------------------------------------------------
        // The request itself. Off the world thread from the first await on.
        // -------------------------------------------------------------------
        private static async Task AskAsync(
            PlayerBot bot,
            Mobile speaker,
            string speech,
            string system,
            List<Turn> turns,
            string botName,
            string speakerName,
            string fallbackCategory)
        {
            // Snapshot the connection HERE, before the first await: [OllamaChat
            // reload can swap the client and the endpoint mid-request, and
            // this request belongs to the settings it was built with.
            var http = _http;
            var endpoint = _endpoint;

            var reply = await PostChatAsync(http, endpoint, system, turns, speech)
                .ConfigureAwait(false);

            // Sanitize turns a blank, meta or otherwise unusable answer into
            // null, which Complete handles as the silent canned fallback.
            var text = reply.Text == null ? null : Sanitize(reply.Text, botName);

            OnMainThread(() => Complete(
                bot, speaker, botName, speakerName, speech, text,
                fallbackCategory, reply.Problem, reply.CoolDownSeconds));
        }

        // -------------------------------------------------------------------
        // PostChatAsync — one /api/chat exchange, with the thinking retry.
        //
        // Every request asks for "think": false, because a Thinking model
        // otherwise spends the whole num_predict budget in message.thinking
        // and answers with "". A model that does not know the field at all
        // (or has thinking on in a config that says true) rejects it with
        // HTTP 400 "does not support thinking"; then it is sent once more
        // without the field and skipped for that model for the session.
        //
        // Runs off the world thread; returns everything the caller needs as
        // plain values, so nothing here touches a Mobile.
        // -------------------------------------------------------------------
        private static async Task<ChatReply> PostChatAsync(
            HttpClient http,
            string endpoint,
            string system,
            List<Turn> turns,
            string speech)
        {
            var reply = new ChatReply();

            if (http == null)
            {
                reply.Problem = "no http client";
                return reply;
            }

            var model = _model;
            var withThink = !_noThinkModels.ContainsKey(model);

            try
            {
                // At most two trips: with "think", then once without it.
                while (true)
                {
                    var body = BuildBody(system, turns, speech, withThink);

                    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                    using var response = await http
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead)
                        .ConfigureAwait(false);

                    var payload = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);

                    if (response.IsSuccessStatusCode)
                    {
                        reply.Text = ExtractContent(payload) ?? "";
                        if (string.IsNullOrWhiteSpace(reply.Text))
                        {
                            // Not a blank line on the admin's screen: say
                            // which of the two empty answers this was.
                            var thinking = ExtractThinking(payload);
                            reply.Problem = string.IsNullOrEmpty(thinking)
                                ? "empty reply — message.content was blank (check the model)"
                                : _think
                                    ? $"empty reply — {thinking.Length} chars went to message.thinking (set \"think\": false)"
                                    : $"empty reply — {thinking.Length} chars went to message.thinking even with \"think\": false";
                        }
                        return reply;
                    }

                    var detail = ExtractError(payload);

                    // The model refused the thinking switch itself. Drop the
                    // field and ask again; a 400 for any other reason will
                    // fail the same way and be reported below.
                    if (withThink && (int)response.StatusCode == 400)
                    {
                        _noThinkModels[model] = 0;
                        withThink = false;
                        if (_logToConsole)
                        {
                            Console.WriteLine(
                                $"[ollama] {model} refused \"think\" ({detail ?? "HTTP 400"}) — retrying without it");
                        }
                        continue;
                    }

                    reply.Problem = detail == null
                        ? $"HTTP {(int)response.StatusCode}"
                        : $"HTTP {(int)response.StatusCode}: {detail}";
                    // A wrong model name or a wedged server will not fix
                    // itself on the next sentence; stop hammering it.
                    reply.CoolDownSeconds = 60;
                    return reply;
                }
            }
            catch (TaskCanceledException)
            {
                // HttpClient.Timeout — the model was still warming up, or the
                // whole 12B is too slow for this box.
                reply.Problem = $"timed out after {_timeoutSeconds}s";
                reply.CoolDownSeconds = 45;
            }
            catch (HttpRequestException ex)
            {
                // Ollama not running, or not on this port. This is the normal
                // state for most installs, so it stays quiet and cheap.
                reply.Problem = ex.Message;
                reply.CoolDownSeconds = 45;
            }
            catch (Exception ex)
            {
                reply.Problem = $"{ex.GetType().Name}: {ex.Message}";
            }

            return reply;
        }

        // -------------------------------------------------------------------
        // Complete — back on the world thread: counters, the line, the
        // fallback. Called exactly once per request.
        // -------------------------------------------------------------------
        private static void Complete(
            PlayerBot bot,
            Mobile speaker,
            string botName,
            string speakerName,
            string speech,
            string text,
            string fallbackCategory,
            string problem,
            int coolDownSeconds)
        {
            _inFlight--;
            if (_inFlight < 0)
            {
                _inFlight = 0;
            }

            if (bot != null)
            {
                _busy.Remove(bot.Serial);
            }

            if (problem != null)
            {
                _lastProblem = problem;
                _lastProblemAt = Core.Now;
                if (coolDownSeconds > 0)
                {
                    _downUntil = Core.Now + TimeSpan.FromSeconds(coolDownSeconds);
                }
                if (_logToConsole)
                {
                    Console.WriteLine($"[ollama] {problem} — falling back to canned lines");
                }
            }

            // The world moved on while the model was thinking: dead, hidden,
            // in a fight, gone. Say nothing at all.
            if (bot == null || bot.Deleted || !bot.Alive || bot.Hidden || bot.LoggingOut ||
                bot.Combatant != null || bot.Map == null || bot.Map == Map.Internal)
            {
                if (problem == null)
                {
                    _fellBack++;
                }
                return;
            }

            var line = text;
            if (string.IsNullOrEmpty(line))
            {
                // The silent fallback: the same shrug the responder would
                // have given, so a missing Ollama is invisible in play.
                line = ChatLibrary.PickRandom(fallbackCategory);
                _fellBack++;
            }
            else
            {
                _answered++;
                Remember(bot, speaker, speech, line);
            }

            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            if (speaker != null && !speaker.Deleted && speaker.Map == bot.Map)
            {
                var d = bot.GetDirectionTo(speaker);
                if (bot.Direction != d)
                {
                    bot.Direction = d;
                }
            }

            try
            {
                bot.Say(line);
            }
            catch (Exception ex)
            {
                _lastProblem = $"{ex.GetType().Name}: {ex.Message}";
                _lastProblemAt = Core.Now;
                return;
            }

            if (_logToConsole)
            {
                var source = text == null ? "canned" : _model;
                Console.WriteLine($"[ollama:{source}] {botName} answers {speakerName}: {line}");
            }
        }

        // -------------------------------------------------------------------
        // Main-thread dispatch. Core.LoopContext is the engine's own queue
        // (Server/EventLoopTasks.cs) and runs in the same slice as timers, so
        // whatever runs through it may touch the world.
        // -------------------------------------------------------------------
        private static void OnMainThread(Action action)
        {
            var context = Core.LoopContext;

            if (context == null || ReferenceEquals(SynchronizationContext.Current, context))
            {
                Guarded(action);
                return;
            }

            context.Post(() => Guarded(action));
        }

        private static void Guarded(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // A chat line is never worth taking the shard down for.
                Console.WriteLine($"[ollama] reply dispatch failed: {ex.Message}");
            }
        }

        // -------------------------------------------------------------------
        // Request body: Ollama's /api/chat shape. Written by hand with
        // Utf8JsonWriter rather than reflection-based serialization, so
        // nothing here depends on trimming or on a source-generated context.
        // -------------------------------------------------------------------
        private static byte[] BuildBody(string system, List<Turn> turns, string speech, bool withThink)
        {
            var buffer = new ArrayBufferWriter<byte>(1024);

            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteString("model", _model);
                w.WriteBoolean("stream", false);
                if (withThink)
                {
                    // Root-level switch, not under options: this is what
                    // keeps a Thinking model from answering with "".
                    w.WriteBoolean("think", _think);
                }
                if (!string.IsNullOrWhiteSpace(_keepAlive))
                {
                    w.WriteString("keep_alive", _keepAlive);
                }

                w.WriteStartArray("messages");
                WriteMessage(w, "system", system);

                if (turns != null)
                {
                    for (var i = 0; i < turns.Count; i++)
                    {
                        WriteMessage(w, turns[i].FromBot ? "assistant" : "user", turns[i].Text);
                    }
                }

                WriteMessage(w, "user", speech);
                w.WriteEndArray();

                w.WriteStartObject("options");
                w.WriteNumber("temperature", _temperature);
                w.WriteNumber("num_predict", _numPredict);
                w.WriteEndObject();

                w.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }

        private static void WriteMessage(Utf8JsonWriter w, string role, string content)
        {
            w.WriteStartObject();
            w.WriteString("role", role);
            w.WriteString("content", content ?? "");
            w.WriteEndObject();
        }

        private static string ExtractContent(byte[] payload)
        {
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.Object &&
                    message.TryGetProperty("content", out var content) &&
                    content.ValueKind == JsonValueKind.String)
                {
                    return content.GetString();
                }
            }
            catch (JsonException)
            {
                // Not JSON at all: a proxy error page, or the port answering
                // with something else entirely.
            }

            return null;
        }

        // message.thinking — a Thinking model's reasoning trace, kept apart
        // from the answer. Only read to explain an empty message.content.
        private static string ExtractThinking(byte[] payload)
        {
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.Object &&
                    message.TryGetProperty("thinking", out var thinking) &&
                    thinking.ValueKind == JsonValueKind.String)
                {
                    return thinking.GetString();
                }
            }
            catch (JsonException)
            {
                // Same as ExtractContent: not JSON, nothing to explain.
            }

            return null;
        }

        private static string ExtractError(byte[] payload)
        {
            try
            {
                using var doc = JsonDocument.Parse(payload);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out var error) &&
                    error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString();
                }
            }
            catch (JsonException)
            {
                // Fall through to null; the status code is enough.
            }

            return null;
        }

        // -------------------------------------------------------------------
        // Sanitize — a model writes for a chat window, not for a 1999
        // overhead line: strip the wrapping quotes and markdown, flatten
        // newlines, drop name prefixes, and cut it to something a person
        // would type.
        // -------------------------------------------------------------------
        private static string Sanitize(string raw, string botName)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var text = raw.Trim();

            // "Tobias: aye the forge is up north" → drop the speaker label.
            var first = FirstName(botName);
            if (first.Length > 1 && text.Length > first.Length + 1 && text[first.Length] == ':' &&
                text.StartsWith(first, StringComparison.OrdinalIgnoreCase))
            {
                text = text[(first.Length + 1)..].Trim();
            }

            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (c == '*' || c == '`')
                {
                    continue;   // no asterisk emotes, no markdown
                }
                sb.Append(char.IsControl(c) ? ' ' : c);
            }

            text = sb.ToString();

            // Quotes / list markers around the line.
            text = text.Trim().Trim('"', '\'', '“', '”', '‘', '’');
            while (text.StartsWith("- ", StringComparison.Ordinal) ||
                   text.StartsWith("> ", StringComparison.Ordinal))
            {
                text = text[2..].Trim();
            }

            // Flatten whitespace: one overhead line, always.
            var flat = new StringBuilder(text.Length);
            var space = false;
            foreach (var c in text)
            {
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                {
                    if (!space && flat.Length > 0)
                    {
                        flat.Append(' ');
                        space = true;
                    }
                    continue;
                }
                space = false;
                flat.Append(c);
            }

            text = flat.ToString().Trim();

            if (text.Length == 0 || LooksLikeMeta(text))
            {
                return null;
            }

            return Clip(text, _maxReplyChars);
        }

        // The model breaking character is worse than a shrug.
        private static bool LooksLikeMeta(string text)
        {
            var l = text.ToLowerInvariant();

            return l.Contains("as an ai") ||
                   l.Contains("language model") ||
                   l.Contains("i am an ai") ||
                   l.Contains("i'm an ai") ||
                   l.Contains("i am a bot") ||
                   l.Contains("i'm a bot") ||
                   l.Contains("chatgpt") ||
                   l.Contains("openai");
        }

        private static string Clip(string text, int max)
        {
            if (text == null)
            {
                return null;
            }

            text = text.Trim();
            if (text.Length <= max)
            {
                return text;
            }

            // Cut on a word boundary so the line doesn't end mid-word.
            var cut = text.LastIndexOf(' ', Math.Min(max, text.Length - 1));
            if (cut < max / 2)
            {
                cut = max;
            }

            return text[..cut].TrimEnd(',', ' ', '.') ;
        }

        // -------------------------------------------------------------------
        // The character sheet the model gets. Kept to what a 12B model can
        // hold: who it is, what it is doing, how people talk in this world.
        // -------------------------------------------------------------------
        private static string BuildSystemPrompt(PlayerBot bot, Mobile speaker)
        {
            var sb = new StringBuilder(900);

            sb.Append("You are ").Append(bot.Name).Append(", ");
            var tier = TierWords(bot.SkillTier);
            if (tier.Length > 0)
            {
                sb.Append(Article(tier)).Append(' ').Append(tier).Append(' ');
            }
            else
            {
                sb.Append("a ");
            }
            sb.Append(ClassWords(bot.Class));
            sb.Append(" on an Ultima Online shard. The year in game is 1999 (the T2A era). ");
            sb.Append("You are one of the player characters living in this world — ");
            sb.Append("not an NPC, not a game master, not an assistant, and never an AI or a bot.\n");

            var activity = ActivityWords(bot);
            if (!string.IsNullOrEmpty(activity))
            {
                sb.Append("Right now you are ").Append(activity).Append(".\n");
            }

            var town = SafeTown(bot);
            if (!string.IsNullOrEmpty(town))
            {
                sb.Append("You are around ").Append(town).Append(".\n");
            }

            if (bot.Guild is { } guild && !string.IsNullOrWhiteSpace(guild.Name))
            {
                sb.Append("You run with ").Append(guild.Name);
                if (!string.IsNullOrWhiteSpace(guild.Abbreviation))
                {
                    sb.Append(" [").Append(guild.Abbreviation).Append(']');
                }
                sb.Append(".\n");
            }
            else
            {
                var shardGuild = BotGuilds.Get(bot.BotGuildIndex);
                if (shardGuild != null)
                {
                    sb.Append("You run with ").Append(shardGuild.Name)
                      .Append(" [").Append(shardGuild.Tag).Append("].\n");
                }
            }

            var traits = TraitWords(bot.Personality.Traits);
            if (traits != null)
            {
                sb.Append("People would call you ").Append(traits).Append(".\n");
            }

            sb.Append("The player talking to you is ").Append(speaker.Name);
            sb.Append(", standing right next to you.\n");

            sb.Append(
                "How you talk: like a real person typing in Ultima Online in 1999. " +
                "One or two short sentences, no more. Casual, mostly lowercase, typos are fine. " +
                "No asterisks, no emotes, no stage directions, no lists, no markdown. " +
                "Do not ask the player a question back unless it is the natural thing to say next. " +
                "Never explain yourself, never mention being a bot, a model, a game or a shard.\n");

            sb.Append(
                "You know Britannia the way a player does: Britain, Vesper, Trinsic, Minoc, Moonglow, Yew; " +
                "dungeons like Despise, Deceit and Shame; reagents, bandages, halberds, recall runes, " +
                "vendors and the bank. You are not a tour guide — if you don't know something, say so " +
                "the way a player would.\n");

            sb.Append(
                "Answer in the language the player wrote in: Korean if they wrote Korean, English if " +
                "they wrote English, with the same casual gamer tone either way.\n");

            sb.Append("Examples of your voice:\n");
            sb.Append("aye the forge is up by the moongate\n");
            sb.Append("no idea m8, ask the smith, he'd know\n");
            sb.Append("just got back from despise, bloody reds at the mouth\n");
            sb.Append("아 그거 은행 앞 대장장이한테 물어봐 끗\n");

            return sb.ToString();
        }

        private static string ActivityWords(PlayerBot bot)
        {
            var behavior = bot.Behavior;
            if (behavior == null)
            {
                return null;
            }

            var name = behavior.SerializableName;
            string status = null;
            try
            {
                status = behavior.GetStatusLine(bot);
            }
            catch (Exception)
            {
                // Purely decorative for the prompt.
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                status = Clip(status, 110);
                return string.IsNullOrEmpty(name) ? status : $"{name} ({status})".ToLowerInvariant();
            }

            return string.IsNullOrEmpty(name) ? null : name.ToLowerInvariant();
        }

        private static string SafeTown(PlayerBot bot)
        {
            try
            {
                return BotHangouts.TownNear(bot.Location);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string TraitWords(PersonalityTrait traits)
        {
            if (traits == PersonalityTrait.None)
            {
                return null;
            }

            var sb = new StringBuilder();
            Append(sb, traits, PersonalityTrait.Restless, "restless");
            Append(sb, traits, PersonalityTrait.Homebody, "a homebody");
            Append(sb, traits, PersonalityTrait.Brave, "brave");
            Append(sb, traits, PersonalityTrait.Cautious, "careful");
            Append(sb, traits, PersonalityTrait.Wealthy, "well off");
            Append(sb, traits, PersonalityTrait.Rough, "rough around the edges");

            return sb.Length == 0 ? null : sb.ToString();
        }

        private static void Append(StringBuilder sb, PersonalityTrait traits, PersonalityTrait bit, string word)
        {
            if (!traits.HasFlag(bit))
            {
                return;
            }
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }
            sb.Append(word);
        }

        private static string ClassWords(BotClass botClass) => botClass switch
        {
            BotClass.Warrior        => "warrior",
            BotClass.Mage           => "mage",
            BotClass.Fencer         => "fencer",
            BotClass.Archer         => "archer",
            BotClass.Tamer          => "tamer",
            BotClass.Crafter        => "craftsman",
            BotClass.Healer         => "healer",
            BotClass.Thief          => "thief",
            BotClass.Bard           => "bard",
            BotClass.Ranger         => "ranger",
            BotClass.Smith          => "blacksmith",
            BotClass.Tailor         => "tailor",
            BotClass.Fisherman      => "fisherman",
            BotClass.Lumberjack     => "lumberjack",
            BotClass.Miner          => "miner",
            BotClass.TreasureHunter => "treasure hunter",
            BotClass.Merchant       => "merchant",
            BotClass.Carpenter      => "carpenter",
            _                       => "adventurer",
        };

        private static string TierWords(BotSkillTier tier) => tier switch
        {
            BotSkillTier.Apprentice  => "apprentice",
            BotSkillTier.Journeyman  => "journeyman",
            BotSkillTier.Adept       => "adept",
            BotSkillTier.Expert      => "expert",
            BotSkillTier.Master      => "master",
            BotSkillTier.Grandmaster => "grandmaster",
            _                        => "",
        };

        private static string Article(string word) =>
            word.Length > 0 && "aeiou".IndexOf(word[0]) >= 0 ? "an" : "a";

        private static string FirstName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "";
            }
            var space = name.IndexOf(' ');
            return space > 0 ? name[..space] : name;
        }

        // -------------------------------------------------------------------
        // Config helpers — a missing or wrong-typed key keeps the default
        // instead of throwing.
        // -------------------------------------------------------------------
        private static bool Bool(JsonElement root, string name, bool fallback) =>
            root.TryGetProperty(name, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? e.GetBoolean()
                : fallback;

        private static string Str(JsonElement root, string name, string fallback) =>
            root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(e.GetString())
                ? e.GetString()
                : fallback;

        private static int Int(JsonElement root, string name, int fallback) =>
            root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number &&
            e.TryGetInt32(out var v)
                ? v
                : fallback;

        private static double Num(JsonElement root, string name, double fallback) =>
            root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number &&
            e.TryGetDouble(out var v)
                ? v
                : fallback;

        private static string EnvStr(string name, string fallback)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }

        private static bool EnvBool(string name, bool fallback)
        {
            var v = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(v))
            {
                return fallback;
            }

            return v.Trim().ToLowerInvariant() switch
            {
                "1" or "true" or "on" or "yes" => true,
                "0" or "false" or "off" or "no" => false,
                _ => fallback,
            };
        }

        private static int EnvInt(string name, int fallback)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return int.TryParse(v, out var n) ? n : fallback;
        }

        // -------------------------------------------------------------------
        // [OllamaChat — status, toggle, reload, and a live test request.
        // -------------------------------------------------------------------
        [Usage("OllamaChat [on|off|reload|test <text>]")]
        [Description("Show or change the Ollama bot-chat bridge.")]
        private static void OnCommand(CommandEventArgs e)
        {
            var from = e.Mobile;
            if (from == null)
            {
                return;
            }

            var arg = (e.ArgString ?? "").Trim();
            var sub = e.Length > 0 ? e.GetString(0).ToLowerInvariant() : "";

            switch (sub)
            {
                case "on":
                    SetEnabled(true, from);
                    return;
                case "off":
                    SetEnabled(false, from);
                    return;
                case "reload":
                    Load();
                    from.SendMessage(0x35, "Ollama chat settings reloaded.");
                    return;
                case "test":
                {
                    var text = arg.Length > sub.Length ? arg[sub.Length..].Trim() : "";
                    if (text.Length == 0)
                    {
                        text = "hey, what are you up to?";
                    }
                    RunTest(from, text);
                    return;
                }
            }

            from.SendMessage(0x35, $"Ollama bot chat: {(_enabled ? "ON" : "OFF")}");
            from.SendMessage(0x35, $"  endpoint: {_endpoint}");
            from.SendMessage(0x35, $"  model: {_model} (timeout {_timeoutSeconds}s, keep_alive {_keepAlive})");
            from.SendMessage(0x35,
                $"  thinking: {(_think ? "on" : "off")}" +
                (_noThinkModels.ContainsKey(_model) ? " — model refused the field, omitted" : ""));
            from.SendMessage(0x35,
                $"  asked {_asked} · answered {_answered} · canned fallback {_fellBack} · skipped {_skipped}");
            from.SendMessage(0x35,
                $"  limits: range {_range}, 1 per {_minSecondsPerBot:0.#}s per bot, " +
                $"{_maxConcurrent} at once, {_maxCallsPerMinute}/min");
            if (!string.IsNullOrEmpty(_lastProblem))
            {
                from.SendMessage(0x22,
                    $"  last problem ({_lastProblemAt:HH:mm:ss}): {Clip(_lastProblem, 160)}");
            }
            if (Core.Now < _downUntil)
            {
                from.SendMessage(0x22,
                    $"  cooling off for another {(int)(_downUntil - Core.Now).TotalSeconds}s");
            }
            from.SendMessage(0x3B, $"  config: {_configPath}");
        }

        private static void SetEnabled(bool on, Mobile from)
        {
            _enabled = on;
            if (on)
            {
                _downUntil = DateTime.MinValue;
            }

            from.SendMessage(0x35, $"Ollama bot chat: {(on ? "ON" : "OFF")} (this session)");
            Console.WriteLine($"[ollama] {from.Name} turned it {(on ? "on" : "off")}");
        }

        // A one-shot request straight from the admin, bypassing every gate,
        // so "the bots just shrug" can be told apart from "Ollama is down".
        // It goes through the same PostChatAsync the bots use, thinking
        // retry included, so what answers here is what would answer in play.
        private static void RunTest(Mobile from, string text)
        {
            var serial = from.Serial;
            var system = "You are a player character on a 1999 Ultima Online shard. " +
                         "Answer in one short sentence, casually, in character.";
            var http = _http;
            var endpoint = _endpoint;
            var model = _model;

            from.SendMessage(0x35, $"Ollama test → {model}: \"{text}\"");
            Console.WriteLine($"[ollama] test from {from.Name}: {text}");

            _ = Task.Run(async () =>
            {
                var reply = await PostChatAsync(http, endpoint, system, null, text)
                    .ConfigureAwait(false);

                // Never print a bare "Ollama test result: " again: a blank
                // content is reported as the diagnosis it is.
                var result = !string.IsNullOrWhiteSpace(reply.Text)
                    ? reply.Text
                    : reply.Problem ?? "(empty reply — check thinking/model)";

                OnMainThread(() =>
                {
                    var admin = World.FindMobile(serial);
                    admin?.SendMessage(0x35, $"Ollama test result: {Clip(result, 300)}");
                    Console.WriteLine($"[ollama] test result: {result}");
                });
            });
        }

        // -------------------------------------------------------------------
        // Shipped defaults. Written once; edit the file afterwards.
        // -------------------------------------------------------------------
        private const string DefaultConfigText =
            """
            {
              "//": "Ollama bridge for PlayerBot conversation. Restart or [OllamaChat reload after editing.",
              "enabled": true,
              "endpoint": "http://localhost:11434/api/chat",
              "model": "gemma4:12b",
              "timeoutSeconds": 15,
              "range": 10,
              "minSecondsPerBot": 10,
              "maxConcurrentRequests": 2,
              "minSecondsBetweenCalls": 1.5,
              "maxCallsPerMinute": 12,
              "maxReplyChars": 240,
              "temperature": 0.8,
              "numPredict": 200,
              "think": false,
              "keepAlive": "10m",
              "logToConsole": true
            }

            """;
    }
}
