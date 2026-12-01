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
// The prompt is a character sheet AND a body: BuildSystemPrompt reads the
// bot's own hit points, what is actually on it (how much gear, whether its
// hands are free, whether it is standing there naked after a death) and how
// recently it dropped, and says so in the first person. A model that does
// not know it is bleeding answers "how are you" like a stranger reading a
// sheet; a model told "HP 8/88, badly hurt, hands empty" answers like the
// person who is bleeding, and cannot promise gear that is lying on a corpse.
// Every answer is Korean, first person, 반말 — that is the rule with the
// most force in the prompt (see the 말할 때 반드시 지켜라 block).
//
// Whose line it is to answer: the fixed keyword replies in
// BotSpeechResponder and BotGuildChat are the FALLBACK now, not the gate.
// Anything a player actually says to a bot — a Korean "뭐해", a statement
// with no question mark, a sentence that happens to start with 안녕 — is
// offered to the model first; what still goes first is what DOES something
// (a trade, a party invite, a shop price). With Ollama off, not one line of
// that changes: the keyword replies answer exactly as they did in 1999.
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
using Server.Guilds;
using Server.Items;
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

        // Conversation memory. A stranger gets the last few exchanges; a
        // guildmate gets a much longer memory, because a guild is where a
        // conversation picks up again ten minutes later ("그 던전 어땠다고?").
        private const int MaxHistoryTurns = 8;       // 4 exchanges, a stranger
        private const int GuildHistoryTurns = 30;    // 15 exchanges, a guildmate
        private static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan GuildHistoryWindow = TimeSpan.FromMinutes(45);

        // A guildmate answers across a bank floor, not just at arm's length,
        // and sooner: they are the people you are actually playing with.
        private const int GuildRangeBonus = 6;
        private const int MaxRange = 20;
        private const double GuildCoolDownShare = 0.4;

        // The guild sage's reference note, beside config.json. Written with
        // the T2A basics on first start so it can be edited afterwards.
        private const string GuideFile = "t2a-guide.txt";
        private const int MaxGuideChars = 12000;

        // ---- settings, from config.json / env ---------------------------
        private static bool _enabled = true;
        private static string _endpoint = DefaultEndpoint;
        private static string _model = DefaultModel;
        private static int _timeoutSeconds = 15;
        private static int _range = 10;
        private static double _minSecondsPerBot = 3.0;
        private static int _maxConcurrent = 2;
        private static double _minSecondsBetweenCalls = 1.5;
        private static int _maxCallsPerMinute = 12;
        private static int _maxReplyChars = 240;
        private static double _temperature = 0.8;
        private static int _numPredict = 200;
        private static bool _think = false;
        private static string _keepAlive = "10m";
        private static bool _logToConsole = true;

        // Guild chat: the elder answers at most once per utterance, and then
        // stays quiet for this long so the channel never turns into a wall
        // of bot text. guildSageName pins the sage to one bot by name.
        private static double _guildChatCooldownSeconds = 5.0;
        private static string _guildSageName = "";

        // How long a bot stays quiet after taking one line, once the model
        // has it. A conversation is a rhythm: the reply lands, and the next
        // line follows while the player is still standing there. Ten or
        // fifteen seconds of silence reads as a bot that stopped listening,
        // so a taken line buys three to five seconds of quiet — enough to
        // stop a room answering in chorus, short enough to keep going.
        private const double TalkCooldownMin = 3.0;
        private const double TalkCooldownMax = 5.0;

        // A guildmate's floor, under the per-bot setting: you answer a
        // friend across the bank repeatedly, not once a dungeon room.
        private const double GuildTalkCooldownMin = 2.0;

        private static string _configPath;
        private static string _guidePath;
        private static string _guide = "";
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

        // Guild channel state, also MAIN THREAD ONLY. The history belongs to
        // the guild rather than to one player: the whole guild is listening,
        // and the follow-up question often comes from someone else.
        private static readonly Dictionary<Guild, DateTime> _guildSaidAt = new();
        private static readonly Dictionary<Guild, DateTime> _guildHistoryAt = new();
        private static readonly Dictionary<Guild, List<Turn>> _guildHistory = new();
        private static readonly HashSet<Serial> _guildBusy = new();
        private static readonly Queue<DateTime> _recentCalls = new();
        private static int _inFlight;
        private static DateTime _nextCallAt = DateTime.MinValue;
        private static DateTime _downUntil = DateTime.MinValue;

        // ---- counters (for [OllamaChat) ---------------------------------
        private static int _asked;
        private static int _answered;
        private static int _fellBack;
        private static int _skipped;
        private static int _guildAsked;
        private static int _guildAnswered;
        private static int _guildSkipped;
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
                    _guildChatCooldownSeconds = Num(root, "guildChatCooldownSeconds", _guildChatCooldownSeconds);
                    _guildSageName = Str(root, "guildSageName", _guildSageName).Trim();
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
            _guildChatCooldownSeconds = Math.Clamp(_guildChatCooldownSeconds, 2, 600);
            if (_guildSageName.Length > 24)
            {
                _guildSageName = _guildSageName[..24];
            }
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

            // The T2A note the guild sage answers from. It sits next to
            // config.json so an owner can rewrite it without a rebuild.
            LoadGuide();

            _loaded = true;
            Console.WriteLine(
                $"[ollama] {( _enabled ? "on" : "off" )} · {_endpoint} · model {_model} · " +
                $"timeout {_timeoutSeconds}s · config {_configPath}");
            Console.WriteLine(
                $"[ollama] guild sage: 1 answer per {_guildChatCooldownSeconds:0.#}s per guild · " +
                $"guide {_guide.Length} chars · {_guidePath}");
        }

        // -------------------------------------------------------------------
        // LoadGuide — the reference note the guild sage answers from.
        //
        // Written once with the T2A basics, then never touched again: the
        // file belongs to the owner, and a shard that ships its own is read
        // as it is. A missing or unreadable file falls back to the same text
        // held in code, so a read-only install still has a working sage.
        // -------------------------------------------------------------------
        private static void LoadGuide()
        {
            var dir = Path.Combine(Core.BaseDirectory, "Data", ConfigDir);
            _guidePath = Path.Combine(dir, GuideFile);

            try
            {
                if (!File.Exists(_guidePath))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(_guidePath, DefaultT2AGuide);
                    Console.WriteLine($"[ollama] wrote the T2A guide to {_guidePath}");
                }

                _guide = CleanGuide(File.ReadAllText(_guidePath));
            }
            catch (Exception ex)
            {
                _guide = CleanGuide(DefaultT2AGuide);
                Console.WriteLine(
                    $"[ollama] could not read the T2A guide ({ex.Message}) — using the built-in one");
            }

            if (_guide.Length == 0)
            {
                _guide = CleanGuide(DefaultT2AGuide);
            }
        }

        // A long guide is a long prompt on every answer; keep the start of
        // it rather than cutting a line in half.
        private static string CleanGuide(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "";
            }

            var t = text.Trim();
            if (t.Length <= MaxGuideChars)
            {
                return t;
            }

            var cut = t.LastIndexOf('\n', MaxGuideChars - 1);
            if (cut < MaxGuideChars / 2)
            {
                cut = MaxGuideChars;
            }

            return t[..cut].TrimEnd();
        }

        private static void ResetToDefaults()
        {
            _enabled = true;
            _endpoint = DefaultEndpoint;
            _model = DefaultModel;
            _timeoutSeconds = 15;
            _range = 10;
            _minSecondsPerBot = 3.0;
            _maxConcurrent = 2;
            _minSecondsBetweenCalls = 1.5;
            _maxCallsPerMinute = 12;
            _maxReplyChars = 240;
            _temperature = 0.8;
            _numPredict = 200;
            _think = false;
            _keepAlive = "10m";
            _logToConsole = true;
            _guildChatCooldownSeconds = 5.0;
            _guildSageName = "";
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

            if (speech.Length > MaxInputChars)
            {
                return false;
            }

            // A guildmate is a different kind of conversation: the person
            // you actually hunt with, talked to across a bank floor or a
            // dungeon room, with enough memory to pick it back up.
            var guildmate = IsGuildmate(bot, speaker);
            var range = guildmate ? Math.Min(_range + GuildRangeBonus, MaxRange) : _range;
            if (dist > range)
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

            if (!TakeSlot(bot, guildmate))
            {
                return false;
            }

            // Everything the request needs is read HERE, on the world
            // thread, and copied into plain strings/values: the background
            // continuation never touches a Mobile.
            var system = BuildSystemPrompt(bot, speaker, guildmate);
            var turns = SnapshotHistory(bot, speaker);
            var botName = bot.Name;
            var speakerName = speaker.Name;

            // Claim before going async so a second bot doesn't also answer,
            // and so the canned guard covers the seconds the model takes.
            // The guard is a conversation pause, not a silence: 3–5 seconds,
            // the time it takes to read the answer and type the next line.
            BotSpeechResponder.Claim(speaker, lower);
            BotSpeechResponder.SetCooldown(bot, TalkCooldown());

            _asked++;
            _ = AskAsync(bot, speaker, speech.Trim(), system, turns,
                botName, speakerName, fallbackCategory);
            return true;
        }

        // The pause after a taken line: three to five seconds, so the same
        // player can carry the conversation on instead of talking at a wall.
        private static TimeSpan TalkCooldown() =>
            TimeSpan.FromSeconds(
                TalkCooldownMin + Utility.RandomDouble() * (TalkCooldownMax - TalkCooldownMin));

        // -------------------------------------------------------------------
        // BeyondShortGreeting — how much has to follow a hello before the
        // model is worth waking for.
        //
        // English gets a short character count for the same job because a
        // 1999 hello was typed out long ("hi m8 hows it going then"). Korean
        // packs the same meaning into a fraction of the characters — "여기서
        // 뭐해?" is seven and a complete question — so a threshold tuned for
        // English would answer every Korean sentence with a canned "hi" and
        // never send one to the model. Korean is judged by the line instead:
        // a hello, or a hello plus one of its polite endings, and nothing
        // more. See BotKorean.BeyondGreeting. Twelve characters for English:
        // "hello there" is still a hello, "hi, what are you selling" is a
        // sentence with a hello stuck on the front.
        // -------------------------------------------------------------------
        public static bool BeyondShortGreeting(string lower) =>
            BotKorean.HasHangul(lower)
                ? BotKorean.BeyondGreeting(lower)
                : lower.Length > 12;

        // -------------------------------------------------------------------
        // TakeSlot — every reason to refuse is counted, so [OllamaChat can
        // say why a bot answered with a shrug instead of the model.
        // -------------------------------------------------------------------
        private static bool TakeSlot(PlayerBot bot, bool guildmate)
        {
            var serial = bot.Serial;
            var now = Core.Now;

            if (_busy.Contains(serial))
            {
                // Still thinking about the last thing this player said.
                _skipped++;
                return false;
            }

            // A guildmate's cooldown is shorter: you answer a friend across
            // the bank repeatedly, not once every few seconds.
            var perBot = guildmate
                ? Math.Max(GuildTalkCooldownMin, _minSecondsPerBot * GuildCoolDownShare)
                : _minSecondsPerBot;

            if (_lastAskAt.TryGetValue(serial, out var last) &&
                now - last < TimeSpan.FromSeconds(perBot))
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
            _guildHistory.Clear();
            _guildHistoryAt.Clear();
            _guildSaidAt.Clear();
            _guildBusy.Clear();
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

            var window = IsGuildmate(bot, speaker) ? GuildHistoryWindow : HistoryWindow;
            if (_historyAt.TryGetValue(serial, out var at) && Core.Now - at > window)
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
            var turns = HistoryTurnsFor(IsGuildmate(bot, speaker));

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
                list = new List<Turn>(turns);
                _history[serial] = list;
            }

            list.Add(new Turn(false, Clip(playerLine, 200)));
            list.Add(new Turn(true, Clip(botLine, 200)));

            while (list.Count > turns)
            {
                list.RemoveAt(0);
            }

            _historyAt[serial] = Core.Now;
        }

        // How many turns (player line + bot line, so two per exchange) a
        // conversation is remembered for. Guildmates get the long one.
        public static int HistoryTurnsFor(bool guildmate) =>
            guildmate ? GuildHistoryTurns : MaxHistoryTurns;

        // Are these two in the same real guild? BotGuildIndex alone is not a
        // guild — it is a name suffix — so only a shared Server.Guilds.Guild
        // counts, which is also what guild chat itself requires.
        public static bool IsGuildmate(PlayerBot bot, Mobile speaker)
        {
            var a = bot?.Guild;
            var b = speaker?.Guild;
            return a != null && b != null && ReferenceEquals(a, b);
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
        // hold: who it is, what it is doing, how its body is right now, and
        // how people talk in this world.
        // -------------------------------------------------------------------
        private static string BuildSystemPrompt(PlayerBot bot, Mobile speaker, bool guildmate)
        {
            var sb = new StringBuilder(1100);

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

            // The body, read here and now. A model that is not told how it
            // is doing invents a body: a bot at full health says it is
            // dying, one standing naked at the bank says it is wearing its
            // plate, and "how are you" gets a character sheet read back.
            // Hit points, what is actually on, whether the hands are free,
            // and a death within the hour are the four things a player
            // would know about themselves without looking.
            var body = BodyWords(bot);
            if (!string.IsNullOrEmpty(body))
            {
                sb.Append("Your own body right now: ").Append(body).Append('\n');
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

            // A guildmate is not a stranger at the bank: the same guild, a
            // shared hunting ground, and a memory that runs past this
            // minute. Say so, or the model answers like a polite NPC.
            if (guildmate && bot.Guild is { } shared)
            {
                sb.Append("The player talking to you is a guildmate — you are both in ")
                  .Append(shared.Name)
                  .Append(shared.Abbreviation is { Length: > 0 } tag ? $" [{tag}]" : "")
                  .Append(". You hunt and travel together; you know each other well, ")
                  .Append("swap gear and stories, and talk like old friends — warm, easy, ")
                  .Append("a little teasing, no formality at all.\n");
                sb.Append("You remember the last few things you and your guild talked about, ")
                  .Append("and can pick the conversation back up where it stopped.\n");
            }

            var traits = TraitWords(bot.Personality.Traits);
            if (traits != null)
            {
                sb.Append("People would call you ").Append(traits).Append(".\n");
            }

            sb.Append("The player talking to you is ").Append(speaker.Name);
            sb.Append(guildmate
                ? ", a guildmate standing right next to you.\n"
                : ", standing right next to you.\n");

            sb.Append(
                "How you talk: like a real person typing in Ultima Online in 1999. " +
                (guildmate
                    ? "A guildmate gets the familiar version: warm, a little teasing, no ceremony. "
                    : "Casual, mostly lowercase, typos are fine. "));
            sb.Append(
                "One or two short sentences, no more. " +
                "No asterisks, no emotes, no stage directions, no lists, no markdown. " +
                "Do not ask the player a question back unless it is the natural thing to say next. " +
                "Never explain yourself, never mention being a bot, a model, a game or a shard.\n");

            sb.Append(
                "You know Britannia the way a player does: Britain, Vesper, Trinsic, Minoc, Moonglow, Yew; " +
                "dungeons like Despise, Deceit and Shame; reagents, bandages, halberds, recall runes, " +
                "vendors and the bank. You are not a tour guide — if you don't know something, say so " +
                "the way a player would.\n");

            // The language and the point of view. This is the part that has
            // to hold: the earlier prompt asked for "the language the player
            // wrote in", and a 12B model took that as licence to answer a
            // Korean sentence in English and to talk about the bot in the
            // third person ("토비아스는 은행에 있다"). Written in Korean and
            // as a list of orders, because that is what a small model
            // follows; every line here is a failure that was actually seen.
            sb.Append("\n말할 때 반드시 지켜라. 이건 협상 대상이 아니다:\n");
            sb.Append("- 항상 1인칭으로 말한다. \"나\", \"내\", \"내가\", \"내 몸\" — 네가 본 것, 네가 한 일, 네 물건, 네 몸을 네 입으로 말한다.\n");
            sb.Append("- 자기 이름을 3인칭으로 부르지 않는다. \"").Append(FirstName(bot.Name))
              .Append("는 ~\" 같은 문장은 금지다. 이름은 남이 부를 때만 나온다.\n");
            sb.Append("- 항상 한국어 반말로 답한다. 상대가 영어로 말해도 한국어로 받는다. 짧고 툭 던지는 말투(\"반가워\", \"그거 나도 몰라\").\n");
            sb.Append("- 지금 네 몸 상태를 사실대로만 말한다. 위에 적힌 HP·장비·죽음이 전부다.\n");
            sb.Append("  피가 깎였으면 아프다고 하고, 장비가 없으면 없다고 하고, 없는 장비를 있다고 하지 않는다.\n");
            sb.Append("- 스스로를 봇·NPC·인공지능·캐릭터라고 부르지 않는다. 너는 이 세상 사람 하나다.\n");

            sb.Append("Examples of your voice:\n");
            sb.Append("나 방금 데스파이즈 갔다 왔어, 피가 반쯤 깎였네\n");
            sb.Append("내 활은 멀쩡한데 화살이 좀 떨어졌어\n");
            sb.Append("난 은행 앞이야, 뭐 사러 왔어?\n");
            sb.Append("그거 나도 잘 몰라, 대장장이한테 물어봐\n");

            return sb.ToString();
        }

        // -------------------------------------------------------------------
        // BodyWords — the bot's body in the words a player would use.
        //
        // Read on the world thread inside BuildSystemPrompt and copied into
        // the prompt as text, so nothing here survives a world tick. Only
        // what the bot itself would know without opening a paperdoll: hit
        // points, how much gear is on, whether the hands are free, and a
        // death in the last hour.
        // -------------------------------------------------------------------
        private static string BodyWords(PlayerBot bot)
        {
            var max = System.Math.Max(1, bot.HitsMax);
            var hits = System.Math.Clamp(bot.Hits, 0, max);
            var pct = (int)System.Math.Round(100.0 * hits / max);

            var sb = new StringBuilder(240);
            sb.Append("HP ").Append(hits).Append('/').Append(max)
              .Append(" (").Append(pct).Append("%)");

            if (pct <= 15)
            {
                sb.Append(", nearly dead and bleeding");
            }
            else if (pct <= 35)
            {
                sb.Append(", badly hurt");
            }
            else if (pct <= 70)
            {
                sb.Append(", hurt");
            }
            else
            {
                sb.Append(", unhurt");
            }

            // Equipment is what hangs straight off the mobile on a layer;
            // the pack and everything in it hangs off the backpack and is
            // carried, not worn.
            var worn = 0;
            foreach (var item in bot.Items)
            {
                if (item != null && !item.Deleted && item.Layer != Layer.Invalid)
                {
                    worn++;
                }
            }

            var weapon = bot.FindItemOnLayer(Layer.TwoHanded) as BaseWeapon
                         ?? bot.FindItemOnLayer(Layer.OneHanded) as BaseWeapon;
            var shield = bot.FindItemOnLayer(Layer.TwoHanded) as BaseShield;

            if (weapon != null)
            {
                sb.Append(", ").Append(ItemWords(weapon)).Append(" in your hands");
                if (shield != null)
                {
                    sb.Append(" and ").Append(ItemWords(shield)).Append(" on your arm");
                }
            }
            else if (shield != null)
            {
                sb.Append(", nothing in your weapon hand, ").Append(ItemWords(shield))
                  .Append(" on your arm");
            }
            else
            {
                sb.Append(", your hands are empty");
            }

            var armour = worn - (weapon != null ? 1 : 0) - (shield != null ? 1 : 0);
            if (armour >= 4)
            {
                sb.Append(", ").Append(armour).Append(" pieces of armour and clothes on");
            }
            else if (armour > 0)
            {
                sb.Append(", only ").Append(armour).Append(armour == 1 ? " piece" : " pieces")
                  .Append(" of gear on");
            }
            else
            {
                // Nothing worn at all: this is the bot that just came back
                // from a death, or lost a duel, and it is usually standing
                // at the bank in what it was resurrected in.
                sb.Append(", nothing else on you at all");
            }

            // A death in the last hour is still the first thing on the
            // bot's mind: everything it owned is on a corpse somewhere.
            if (bot.LastDeathAt != DateTime.MinValue)
            {
                var since = Core.Now - bot.LastDeathAt;
                if (since >= TimeSpan.Zero && since < TimeSpan.FromMinutes(60))
                {
                    var minutes = (int)since.TotalMinutes;
                    sb.Append(". You died ").Append(minutes < 1 ? "just now" : $"{minutes} minutes ago");
                    if (bot.CorpseRunPending)
                    {
                        sb.Append(" and have not got your corpse back yet, so you own only what is on you");
                    }
                }
            }

            if (bot.RecentDeaths >= 2)
            {
                sb.Append(". You have died ").Append(bot.RecentDeaths).Append(" times in the last hour");
            }

            return sb.Append('.').ToString();
        }

        // The name of one item, the way a player would say it: the Shard's
        // own name if it has one, otherwise the art's ("halberd", "plate
        // chest"), otherwise the type. Lowercased for the prompt, where
        // everything the bot says is lowercase anyway.
        private static string ItemWords(Item item)
        {
            var name = item.Name;
            if (string.IsNullOrWhiteSpace(name) && item.ItemID < TileData.ItemTable.Length)
            {
                name = TileData.ItemTable[item.ItemID].Name;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = item.GetType().Name;
            }

            name = name.Trim().ToLowerInvariant();
            return $"{Article(name)} {name}";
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

        // ===================================================================
        // The guild sage — one bot in the guild answers in guild chat.
        //
        // Guild chat is a channel, not a room: everyone in the guild reads
        // it, and a shard with a hundred guild bots could answer one
        // question with twenty lines. So exactly one bot answers — the
        // guild's elder — once per utterance, with a hush after it. The
        // elder is the same bot every time (a name in config, a bot called
        // Jerry/제리, then a grandmaster mage), because a guild's historian
        // should not change between questions.
        //
        // The answer is built from Distribution/Data/OllamaChat/t2a-guide.txt:
        // a plain note of T2A skill routes, dungeons and rules that whoever
        // runs the shard owns and edits. A local model with no web access
        // invents things about a 1999 shard; given the note, it mostly
        // quotes it, and it can say "I am not sure" when the note is silent.
        // ===================================================================

        // A guild chat conversation keeps this many turns (2 per exchange).
        private const int GuildChannelTurns = 8;

        public static string T2AGuide => _guide;
        public static string GuideFilePath => _guidePath;
        public static string SageName => _guildSageName;

        // Which bot answers for this guild, or null when nobody can.
        // Deterministic: the same guild gets the same sage tonight and
        // after a restart.
        public static PlayerBot PickSage(Guild guild) =>
            guild == null ? null : PickSage(guild.Members);

        public static PlayerBot PickSage(List<Mobile> members)
        {
            if (members == null)
            {
                return null;
            }

            PlayerBot best = null;
            var bestScore = int.MinValue;

            for (var i = 0; i < members.Count; i++)
            {
                if (members[i] is not PlayerBot bot || !UsableSage(bot))
                {
                    continue;
                }

                var score = SageScore(bot);

                // Highest score wins; on a tie the lower serial does, so a
                // guild with identical candidates still has ONE voice.
                if (score > bestScore ||
                    (score == bestScore && best != null && bot.Serial < best.Serial))
                {
                    best = bot;
                    bestScore = score;
                }
            }

            return best;
        }

        // A sage types in guild chat while dead or in a fight too — the
        // channel does not care where the body is — but a logged-out or
        // deleted bot cannot answer for the guild.
        private static bool UsableSage(PlayerBot bot) =>
            !bot.Deleted && bot.Alive && !bot.LoggingOut &&
            bot.Map != null && bot.Map != Map.Internal;

        private static int SageScore(PlayerBot bot)
        {
            var name = bot.Name ?? "";
            var score = 0;

            if (_guildSageName.Length > 0 &&
                name.Contains(_guildSageName, StringComparison.OrdinalIgnoreCase))
            {
                score += 1200;      // the owner named the sage
            }

            if (IsJerry(name))
            {
                score += 600;       // the name the guild already calls the elder
            }

            // A wizard is who a guild asks about the world; a healer or a
            // bard next; then anyone who has been around long enough.
            score += bot.Class switch
            {
                BotClass.Mage => 120,
                BotClass.Healer => 70,
                BotClass.Bard => 60,
                BotClass.Crafter => 40,
                BotClass.Merchant => 30,
                _ => 0,
            };

            score += (int)bot.SkillTier;
            return score;
        }

        private static bool IsJerry(string name) =>
            name.Contains("jerry", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("제리", StringComparison.Ordinal);

        // -------------------------------------------------------------------
        // TryGuildReply — the one entry point BotGuildChat calls for an
        // ordinary line in guild chat. Returns true when a request is in
        // flight; false means "answer however you would have" (which, for
        // ordinary chat, is not at all).
        // -------------------------------------------------------------------
        public static bool TryGuildReply(Guild guild, Mobile speaker, string speech)
        {
            if (!_enabled || guild == null || guild.Disbanded || speaker == null ||
                string.IsNullOrWhiteSpace(speech) || speech.Length > MaxInputChars)
            {
                return false;
            }

            if (!_loaded)
            {
                Load();
            }

            if (Core.Now < _downUntil)
            {
                _guildSkipped++;
                return false;
            }

            var lower = speech.Trim().ToLowerInvariant();
            if (!WorthAnswering(lower))
            {
                _guildSkipped++;
                return false;
            }

            // One answer per utterance, then quiet for a while. Two guilds
            // never share a cooldown; one guild never gets two in a row.
            if (_guildSaidAt.TryGetValue(guild, out var saidAt) &&
                Core.Now - saidAt < TimeSpan.FromSeconds(_guildChatCooldownSeconds))
            {
                _guildSkipped++;
                return false;
            }

            var sage = PickSage(guild);
            if (sage == null || _guildBusy.Contains(sage.Serial))
            {
                _guildSkipped++;
                return false;
            }

            if (!TakeGuildSlot(sage, guild))
            {
                _guildSkipped++;
                return false;
            }

            var system = BuildSagePrompt(sage, guild, speaker);
            var turns = SnapshotGuildHistory(guild);
            var sageName = sage.Name;
            var speakerName = speaker.Name;
            var sageSerial = sage.Serial;

            _guildAsked++;
            _ = AskGuildAsync(guild, sageSerial, speech.Trim(), system, turns,
                sageName, speakerName);
            return true;
        }

        // -------------------------------------------------------------------
        // WorthAnswering — is this line a conversation, or just a noise the
        // channel makes?
        //
        // The first cut of this insisted on a question mark or eight Korean
        // syllables, which is a rule written for a wall of guild text and a
        // bad rule for talking: "뭐해" (two syllables, a whole question),
        // "던전 갔었어" (a statement worth an answer), "렉 걸린다" (something
        // to complain about) all went unanswered while "ㅋㅋㅋㅋㅋㅋㅋㅋ" got
        // through on length alone. So the test is now what it should have
        // been: two letters of real content. A question mark still settles
        // it on its own, in either language, and a line that is nothing but
        // a laugh or an "ㅇㅇ" is still not worth waking a 12B model for.
        //
        // A bare hello is deliberately NOT worth it here: guild chat answers
        // one with a canned hello instantly, and that is the right answer.
        // A hello plus a sentence is a conversation, and comes through.
        // -------------------------------------------------------------------
        public static bool WorthAnswering(string lower)
        {
            if (string.IsNullOrWhiteSpace(lower))
            {
                return false;
            }

            var text = lower.Trim();

            // Nothing but punctuation is not a line at all: "?", "...", ";;".
            var packed = BotKorean.Pack(text);
            if (packed.Length == 0)
            {
                return false;
            }

            // A question is a question, mark or no mark — "뭐?" is a whole
            // question in one syllable, and one the model should answer.
            if (text.Contains('?'))
            {
                return true;
            }

            // "안녕", "hi", "hey there" — the canned hello owns these.
            if (IsOnlyGreeting(text))
            {
                return false;
            }

            // Two characters of real content, then. One syllable with no
            // question mark ("야", "렉") is somebody else's turn; Pack has
            // already dropped the spaces and punctuation, so a run of them
            // cannot make the count.
            if (packed.Length < 2)
            {
                return false;
            }

            return !IsFiller(packed);
        }

        // A pure greeting: a hello, and nothing after it. Korean is judged by
        // shape (BotKorean.BeyondGreeting), English by length, exactly as the
        // local responder already judges it.
        private static bool IsOnlyGreeting(string lower) =>
            BotSpeechResponder.IsGreeting(lower) && !BeyondShortGreeting(lower);

        // Laughter, agreement and the rest of what a channel says without
        // saying anything. Matched against the packed line (lowercase, no
        // spaces, no punctuation), so "ㅋㅋㅋ", "ㅋ ㅋ ㅋ" and "kekekeke" each
        // arrive in one piece. Deliberately short: "good luck" and "nice one"
        // are things people answer.
        private static readonly string[] Filler =
        {
            // laughter / shorthand, Korean
            "ㅋ", "ㅋㅋ", "ㅎ", "ㅎㅎ", "ㅠㅠ", "ㅜㅜ", "ㄳ", "ㅅㄱ", "ㅊㅋ", "ㅂㅂ",
            "ㄴㄴ", "ㅇㅇ", "ㅇㅋ", "ㄱㄱ", "ㄱㅅ", "ㅁㅁ", "헐", "쿠쿠",
            // yes / no / a shrug, Korean
            "네", "예", "응", "웅", "어", "콜", "좋아", "좋아요", "그래", "그래요",
            "맞아", "맞아요", "그렇지", "알겠어", "알겠습니다", "오케이", "오키", "패스",
            // laughter / shorthand, English
            "k", "kk", "lol", "lmao", "rofl", "lmfao", "haha", "hahaha", "heh",
            "kek", "kekeke", "gg", "wp", "ggwp", "omg", "ty", "thx", "np", "brb", "afk",
            // yes / no / a shrug, English
            "ok", "okay", "yes", "yeah", "ya", "yep", "yup", "no", "nah", "sure",
            "cool", "nice", "wow", "meh", "fine", "sup",
        };

        private static bool IsFiller(string packed)
        {
            foreach (var word in Filler)
            {
                if (packed == word)
                {
                    return true;
                }
            }

            return IsLaughter(packed);
        }

        // Laughter repeats itself: ㅋㅋㅋㅋㅋㅋ, ㅎㅎㅎ, hahaha, kekeke, kkkk.
        // The list above can only hold the lengths someone thought of, and
        // the line that started this — eight ㅋ — is exactly the one that got
        // through an eight-character rule. So a line that is one short sound
        // said over and over is a laugh at any length.
        private static readonly string[] LaughUnits =
        {
            "ㅋ", "ㅎ", "ㅠ", "ㅜ", "ha", "he", "ho", "hu", "hi", "ke", "lo", "kk",
        };

        private static bool IsLaughter(string packed)
        {
            if (packed.Length < 2)
            {
                return false;
            }

            for (var unit = 1; unit <= 3 && unit * 2 <= packed.Length; unit++)
            {
                var repeats = true;
                for (var i = unit; i < packed.Length && repeats; i++)
                {
                    repeats = packed[i] == packed[i % unit];
                }

                if (!repeats)
                {
                    continue;
                }

                var head = packed[..unit];
                foreach (var laugh in LaughUnits)
                {
                    if (head == laugh)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // The same global budgets as local chat, plus the per-guild clock.
        // Claimed with the cooldown so a second line typed before the first
        // answer lands finds the guild quiet.
        private static bool TakeGuildSlot(PlayerBot sage, Guild guild)
        {
            var now = Core.Now;

            if (_inFlight >= _maxConcurrent || now < _nextCallAt)
            {
                return false;
            }

            while (_recentCalls.Count > 0 && now - _recentCalls.Peek() > TimeSpan.FromMinutes(1))
            {
                _recentCalls.Dequeue();
            }
            if (_recentCalls.Count >= _maxCallsPerMinute)
            {
                return false;
            }

            _guildBusy.Add(sage.Serial);
            _guildSaidAt[guild] = now;
            _recentCalls.Enqueue(now);
            _nextCallAt = now + TimeSpan.FromSeconds(_minSecondsBetweenCalls);
            _inFlight++;
            return true;
        }

        private static List<Turn> SnapshotGuildHistory(Guild guild)
        {
            if (!_guildHistory.TryGetValue(guild, out var list) || list.Count == 0)
            {
                return null;
            }

            if (_guildHistoryAt.TryGetValue(guild, out var at) &&
                Core.Now - at > GuildHistoryWindow)
            {
                list.Clear();
                return null;
            }

            return new List<Turn>(list);
        }

        private static void RememberGuild(Guild guild, string speakerLine, string sageLine)
        {
            if (guild == null || string.IsNullOrEmpty(sageLine))
            {
                return;
            }

            if (!_guildHistory.TryGetValue(guild, out var list))
            {
                list = new List<Turn>(GuildChannelTurns);
                _guildHistory[guild] = list;
            }

            list.Add(new Turn(false, Clip(speakerLine, 200)));
            list.Add(new Turn(true, Clip(sageLine, 240)));

            while (list.Count > GuildChannelTurns)
            {
                list.RemoveAt(0);
            }

            _guildHistoryAt[guild] = Core.Now;
        }

        // -------------------------------------------------------------------
        // The sage's character sheet plus the note. The note is the point:
        // it is what keeps a 1999 shard's answers from drifting into AOS.
        // -------------------------------------------------------------------
        internal static string BuildSagePrompt(PlayerBot sage, Guild guild, Mobile speaker)
        {
            var sb = new StringBuilder(1600 + _guide.Length);

            sb.Append("You are ").Append(sage.Name).Append(", the old hand of ");
            sb.Append(guild.Name);
            if (!string.IsNullOrWhiteSpace(guild.Abbreviation))
            {
                sb.Append(" [").Append(guild.Abbreviation).Append(']');
            }
            sb.Append(" on an Ultima Online shard running the 1999 rules (the T2A era).\n");

            sb.Append(
                "You have played here for years. Your guild asks you about skills, dungeons, " +
                "towns and how this world works, and you answer in guild chat where the " +
                "whole guild reads it.\n");

            var tier = TierWords(sage.SkillTier);
            if (tier.Length > 0)
            {
                sb.Append("You are a ").Append(tier).Append(' ')
                  .Append(ClassWords(sage.Class)).Append(" yourself.\n");
            }

            sb.Append("The guildmate asking right now is ").Append(speaker.Name).Append(".\n");

            sb.Append("How you answer:\n");
            sb.Append("- One or two short sentences. It is a chat line, not a lecture.\n");
            sb.Append("- 항상 1인칭으로, 한국어 반말로 답한다. \"나\", \"내가\" — 자기 이름을 3인칭으로 부르지 않는다.\n");
            sb.Append("- The notes below are what you know. If they do not cover it, say what you ")
              .Append("remember and admit the doubt — never invent a skill, spell, dungeon, monster or place.\n");
            sb.Append("- This is 1999. No power scrolls, no necromancy, no paladins, no Trammel, ")
              .Append("no AOS item properties. Asked about those, say this world does not have them.\n");
            sb.Append("- Never mention notes, files, prompts, being a bot, a model, a game or a shard.\n");

            if (_guide.Length > 0)
            {
                sb.Append("\nWhat you know — your own notes from years on this shard:\n");
                sb.Append(_guide).Append('\n');
            }

            return sb.ToString();
        }

        // -------------------------------------------------------------------
        // Off the world thread from the first await on. Only serials and the
        // guild reference cross the boundary; nothing here touches a Mobile.
        // -------------------------------------------------------------------
        private static async Task AskGuildAsync(
            Guild guild,
            Serial sageSerial,
            string speech,
            string system,
            List<Turn> turns,
            string sageName,
            string speakerName)
        {
            var http = _http;
            var endpoint = _endpoint;

            var reply = await PostChatAsync(http, endpoint, system, turns, speech)
                .ConfigureAwait(false);

            var text = reply.Text == null ? null : Sanitize(reply.Text, sageName);

            OnMainThread(() => CompleteGuild(
                guild, sageSerial, speech, text, speakerName,
                reply.Problem, reply.CoolDownSeconds));
        }

        // Back on the world thread: the line goes out in guild chat, once.
        private static void CompleteGuild(
            Guild guild,
            Serial sageSerial,
            string speech,
            string text,
            string speakerName,
            string problem,
            int coolDownSeconds)
        {
            _inFlight--;
            if (_inFlight < 0)
            {
                _inFlight = 0;
            }

            _guildBusy.Remove(sageSerial);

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
                    Console.WriteLine(
                        $"[ollama] guild sage: {problem} — staying quiet in guild chat");
                }
                return;     // the channel was silent before this feature too
            }

            var sage = World.FindMobile(sageSerial) as PlayerBot;
            if (sage == null || sage.Deleted || !sage.Alive || sage.LoggingOut ||
                sage.Map == null || sage.Map == Map.Internal || sage.Guild != guild)
            {
                return;
            }

            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            _guildAnswered++;
            RememberGuild(guild, speech, text);

            try
            {
                BotGuildChat.SaySageLine(sage, guild, text);
            }
            catch (Exception ex)
            {
                _lastProblem = $"{ex.GetType().Name}: {ex.Message}";
                _lastProblemAt = Core.Now;
                return;
            }

            if (_logToConsole)
            {
                var who = speakerName ?? "guild";
                Console.WriteLine(
                    $"[ollama:guild] {sage.Name} answers {who} in [{guild.Abbreviation}]: {text}");
            }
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
                $"  guild sage: asked {_guildAsked} · answered {_guildAnswered} · " +
                $"skipped {_guildSkipped} · 1 per {_guildChatCooldownSeconds:0.#}s per guild" +
                (string.IsNullOrEmpty(_guildSageName) ? "" : $" · pinned to {_guildSageName}"));
            from.SendMessage(0x35,
                $"  T2A guide: {_guide.Length} chars{(string.IsNullOrEmpty(_guide) ? " (missing!)" : "")}");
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
            from.SendMessage(0x3B, $"  guide:  {_guidePath}");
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
              "minSecondsPerBot": 3,
              "maxConcurrentRequests": 2,
              "minSecondsBetweenCalls": 1.5,
              "maxCallsPerMinute": 12,
              "maxReplyChars": 240,
              "temperature": 0.8,
              "numPredict": 200,
              "think": false,
              "keepAlive": "10m",
              "logToConsole": true,
              "guildChatCooldownSeconds": 5,
              "guildSageName": ""
            }

            """;

        // -------------------------------------------------------------------
        // DefaultT2AGuide — the T2A note written beside config.json on first
        // start. Plain text, Korean, the way a shard's own players keep it:
        // skill routes, the ten dungeons, the era's rules, and the Lost
        // Lands passages. Edit the file, not this constant.
        // -------------------------------------------------------------------
        private const string DefaultT2AGuide =
            """
            # 울티마 온라인 T2A(1999) 공략 노트 — 길드 현자가 참고하는 자료
            # 이 파일은 마음대로 고쳐도 된다. 서버를 다시 켜거나 [OllamaChat reload 하면 다시 읽는다.
            # '#'으로 시작하는 줄은 주석이다.

            ## 이 서버의 룰
            - T2A(1999) 룰셋이다. 스킬 하나는 최대 100, 스킬 총합 상한은 700. 스탯은 힘+민첩+지능 합이 225까지.
            - 파워스크롤 없음(스킬 100이 끝). 네크로맨시 없음. 팔라딘(치발리) 없음. 부시도·닌자·특수기(AOS) 없음.
            - 트램멜 없음. 필루카 하나뿐이라 도시 밖은 언제나 PK 위험. 보험 없음. 죽으면 장비는 시체에 남는다.
            - AOS 아이템 옵션은 드랍템에 붙지 않는다. 다만 GM이 직접 만든 장비에 붙인 시약 감소·마나 감소 같은 옵션은 이 서버에서 실제로 작동한다.
            - 봇들이 도시와 길드에서 진짜 플레이어처럼 돌아다닌다. 길드 채팅으로 물어보면 길드원 봇이 답한다.

            ## 스킬 수련 루트
            ### 애니멀 테이밍
            - 0~30: 스테이블 NPC(브리튼·문글로우 등)에게 스킬을 산다. 고양이·개·닭·토끼를 테임.
            - 30~50: 델루시아(로스트 랜즈)의 소·양·염소, 젤롬 농장. 말과 승용 라마도 이 구간.
            - 50~70: 다거 아일(문글로우 북쪽 얼음섬)의 북극곰·바다코끼리, 델루시아 숲의 오스타드·라마, 헌츠맨 근처 팀버울프.
            - 70~90: 다거 아일의 스노우 레오파드·화이트 울프, 델루시아 황소, 그리즐리 베어.
            - 90~100: 델루시아 황소·프렌지 오스타드, 그레이트 하트.
            - 테이밍은 성공한 마리 수가 전부다. 테임한 동물은 풀어주고 잡아서 새로 스폰되게 한다.

            ### 매지리 / 메디테이션 / 이밸 / 레지스트
            - 매지리 0~30: 마법 상점 NPC에게 산다(브리튼·문글로우).
            - 30~50: 매직 애로우·큐어·프로텍션. 50~70: 파이어볼·라이트닝·블레스. 70~90: 에너지 볼트·익스플로전. 90~100: 플레임 스트라이크·마나 뱀파이어.
            - 스킬보다 너무 낮은 주문은 오르지 않는다. 지금 스킬 근처 주문을 계속 시전한다. 시약이 든다.
            - 메디테이션: 0~30 산 다음 계속 명상. 마나가 많고 매지리가 높을수록 잘 오른다.
            - 이밸류에이팅 인텔리전스: 몬스터에게 계속 사용. 강한 몬스터일수록 잘 오른다.
            - 레지스트 스펠: 마법을 맞아야 오른다. 파이어볼 쏘는 몬스터에게 맞아준다.

            ### 근접(검술·펜싱·둔기·궁술) / 택틱스 / 아나토미 / 힐링 / 패링
            - 무기는 무기 상점 NPC에게 30~40까지 산다. 그 뒤로는 몬스터를 때린다.
            - 택틱스·아나토미는 같이 올린다. 아나토미는 생물에게 사용해도 오른다.
            - 힐링: 붕대를 자기 몸에 계속 감는다. 0~30은 힐러 NPC에게. 남을 치료하면 더 잘 오른다.
            - 패링은 방패를 들고 맞으면서, 레슬링은 맨손으로 때리면서 오른다.

            ### 바드(뮤지션십·프로보케이션·피스메이킹·디스코던스)
            - 뮤지션십을 먼저 30~40까지 산다(브리튼 바드 길드 등). 악기(류트·하프)가 있어야 한다.
            - 프로보케이션: 몬스터 두 마리를 서로 싸우게 한다. 강한 두 마리일수록 잘 오른다.
            - 피스메이킹·디스코던스: 몬스터에게 계속 사용한다.

            ### 생산직
            - 블랙스미스: 0~30 대장간 NPC에게 산다. 30~50 단검·크리스 같은 적은 철괴템, 50~70 시미터·커틀러스, 70~100 플레이트(고릿·투구·흉갑). 철괴는 미녹 광산에서 캔다(마이닝도 같이 오른다).
            - 테일러링: 0~30 재단사 NPC에게. 양털을 깎아 실을 뽑고 천을 짜서 옷을 만든다. 가죽은 소를 잡아 벗긴다.
            - 팅커링: 0~30 NPC에게. 그 뒤 팅커 툴·자물쇠따개·보석을 만든다.
            - 카펜트리: 0~30 NPC에게. 보드로 방패·상자를 만든다. 보드는 숲에서 벌목.
            - 연금술·인스크립션·요리: NPC에게 30까지 산 뒤 물약·스크롤·음식을 만들면서 올린다. 인스크립션은 빈 두루마리와 시약이 든다.
            - 마이닝·벌목·낚시: 광맥·나무·물가에서 계속. 낚시는 배가 필요하다(부두에서 배를 산다).

            ### 훔치기 계열
            - 히딩: 사람 없는 곳에서 계속 숨는다. 스텔스는 숨은 채로 걸으면 오른다.
            - 스틸링·스누핑: NPC에게 연습한다. 플레이어에게 하면 범죄자가 된다.

            ## 던전
            쉬운 순서: 데스파이즈·로(감옥)·디시트 < 코버터스·쉐임 < 아이스·파이어 < 데스타드·히슬로스 < 테라산 킵.
            - 데스파이즈(Despise): 브리튼 북쪽, 묘지 지나 산길. 리자드맨·헤들리스·오크·에틴·트롤, 깊이 내려가면 오우거 로드. 초중반 사냥과 근접 수련에 좋다.
            - 디시트(Deceit): 다거 아일 동쪽 작은 섬(문글로우 위쪽). 스켈레톤·좀비·구울·미라, 깊이 내려가면 리치·리치 로드·실버 서펜트. 언데드라 힐링·해부 수련에 좋다.
            - 코버터스(Covetous): 베스퍼 서쪽 산속. 입구 쪽은 하피·게이저, 아래층은 물의 정령, 더 깊은 곳은 마법·언데드.
            - 데스타드(Destard): 예우 남쪽, 큰 늪 북쪽 산속. 드래곤·드레이크·와이번. 최상급. 혼자 갈 곳이 아니다.
            - 쉐임(Shame): 예우 남쪽 산기슭. 위층은 흙·공기·불·물 엘리멘탈, 아래층은 포이즌 엘리멘탈·이블 메이지·블러드 엘리멘탈·엘더 게이저. 마법사 중후반 사냥터.
            - 로(Wrong): 북쪽 얼음 섬(Ice Island). 오크·래트맨. 초중반.
            - 아이스(Ice): 같은 얼음 섬. 프로스트 트롤·아이스 엘리멘탈·스노우 엘리멘탈·아이스 스네이크·프로스트 스파이더. 중후반.
            - 파이어(Fire): 파이어 아일랜드 화산. 라바 리자드·파이어 엘리멘탈·이프리트·데몬.
            - 히슬로스(Hythloth): 파이어 아일랜드 깊은 곳. 데몬·발론·엘더 게이저. 이 게임에서 가장 위험한 던전.
            - 테라산 킵(Terathan Keep): 로스트 랜즈 서쪽, 파푸아 근처. 테라산 거미족. 고난도.
            - 오크 케이브: 브리튼 서쪽 산속. 오크·래트맨. 초반.

            ## 도시와 이동
            - 모운게이트로 브리튼·문글로우·예우·스카라 브레·젤롬·매진시아·베스퍼·부캐니어스 덴을 잇는다. 룬을 박아 두고 리콜하는 게 가장 빠르다.
            - 로스트 랜즈(파푸아·델루시아) 가는 법:
              - 파푸아: 문글로우 북쪽 마법 상점의 제단 위에 서서 "recdu"라고 말한다. 돌아올 때는 파푸아 상점 제단에서 "recsu".
              - 델루시아: 트린식 서남쪽 산길(Delucia Passage) 동굴을 지나 동쪽으로 나가면 델루시아. 몽뱃·자이언트 스파이더가 나온다.
              - 배: 트린식 동쪽 바다의 뱀 기둥(Serpent Pillar) 옆에서 "doracron"이라고 말하면 로스트 랜즈 바다로. 돌아올 때는 "sueacron".
            - 로스트 랜즈 안에서는 리콜·게이트·마크가 안 된다. 이 시대 설정이고, 들어가고 나올 때는 통로로 걸어야 한다.
            - 은행은 도시마다 있다. 시약·붕대는 은행과 상점에 쌓아 두고 다닌다.

            ## 초보가 자주 묻는 것
            - "돈 어떻게 벌어?" — 몬스터 loot, 광석·가죽·천 판매, 상점에 물건 팔기. 초반엔 데스파이즈 1층과 로가 무난하다.
            - "죽었어" — 유령이 된 채로 마을 힐러(성전·힐러 건물)에게 가서 부활을 받는다. 유령은 말이 안 통하니 OoOo 한다.
            - "시약 어디서 사?" — 마법 상점(브리튼·문글로우)과 연금술 상점. 은행에 쌓아 두면 편하다.
            - "말 어디서 타?" — 스테이블에서 사거나 야생 말을 테임한다. 말이 죽으면 다시 사야 한다.
            - "왜 애들이 나를 공격해?" — PK(레드)다. 필루카에는 트램멜이 없어서 도시 밖은 언제나 위험하다.

            ## 현자로서의 태도
            - 아는 것은 짧게, 확실하게. 모르는 것은 "그건 가물가물한데"라고 솔직하게 말한다.
            - 이 노트에 없는 스킬·주문·던전·지역을 지어내지 않는다. T2A에 없는 것(파워스크롤·네크로·팔라딘·트램멜)은 "이 시대엔 없다"고 말한다.
            - 길드 채팅이니 한두 문장. 길어지면 "자세한 건 만나서"로 줄인다.
            """;
    }
}
