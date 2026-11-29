# Bots that actually talk — local Ollama chat

By default a bot answers the way a player did in 1999: your name gets "yeah?", a
question gets a shrug. That is the right answer most of the time, but ask Tobias what
the dungeon was like and "dunno" is all you will ever get.

This adds a small layer on top: when the canned reply runs out, the line goes to a
language model running on the same PC through [Ollama](https://ollama.com), and the
bot says what it gets back. Everything else stays exactly as it was.

- Trading, haggling, `WTS`/`WTB`, shop prices, party invites, `lfg`, guild talk and
  every other system command are matched **before** the model is ever consulted.
- Only a real player's speech is sent. A bot talking to a bot never is.
- If Ollama is off, not installed, out of memory or too slow, the bot falls back to
  the same canned line it would have used. Nothing breaks, nobody notices.

## 1. Install Ollama and pull the model

Windows: download the installer from https://ollama.com/download and run it. It stays
in the tray and listens on `http://localhost:11434`.

Then, in a terminal:

    ollama pull gemma4:12b

That is the default model. `ollama list` shows what you have; any chat model you have
pulled can be used instead, see step 3.

Quick check that it is up:

    curl http://localhost:11434/api/tags

## 2. Play

Start UO Offline the usual way. The first start after the update writes

    Distribution/Data/OllamaChat/config.json

with `"enabled": true`, so there is nothing to do if `gemma4:12b` is pulled. Talk to a
bot with its name (`tobias where's the forge`), ask it a question, or just say
something to its face and it answers in character.

In game, as a GM:

    [OllamaChat              status: on/off, endpoint, model, counters, last problem
    [OllamaChat on|off       switch it off (this session; edit the config to persist)
    [OllamaChat reload       re-read config.json, no restart
    [OllamaChat test hello   one request, the answer comes back to you and the console

The console prints one line per answer, and one line the first time something goes
wrong:

    [ollama:gemma4:12b] Tobias answers Aldric: aye the forge is up by the moongate
    [ollama] Connection refused — falling back to canned lines

## 3. Tune it

`Distribution/Data/OllamaChat/config.json`:

| key | default | what it does |
| --- | --- | --- |
| `enabled` | `true` | the whole feature on/off |
| `endpoint` | `http://localhost:11434/api/chat` | Ollama's chat endpoint |
| `model` | `gemma4:12b` | any model you have pulled |
| `timeoutSeconds` | `15` | give up and use the canned line after this |
| `range` | `10` | how far away a bot will still answer |
| `minSecondsPerBot` | `10` | per-bot cooldown, so one player cannot farm one bot |
| `maxConcurrentRequests` | `2` | requests in flight at once |
| `minSecondsBetweenCalls` | `1.5` | global spacing between requests |
| `maxCallsPerMinute` | `12` | bank-full-of-players ceiling; past it you get shrugs |
| `maxReplyChars` | `240` | one overhead line, not a paragraph |
| `temperature` | `0.8` | how loose the answers are |
| `numPredict` | `200` | token cap per answer — the single biggest lever on latency |
| `think` | `false` | ask the model not to spend its budget on a reasoning trace |
| `keepAlive` | `"10m"` | how long Ollama keeps the model in VRAM between lines |
| `logToConsole` | `true` | the `[ollama]` lines |

Environment variables override the file for a one-off try:
`UO_OLLAMA_ENABLED`, `UO_OLLAMA_ENDPOINT`, `UO_OLLAMA_MODEL`, `UO_OLLAMA_TIMEOUT`,
`UO_OLLAMA_THINK`.

### Thinking models

`gemma4:12b` and its kind can reason before answering. Their reasoning comes back in
Ollama's `message.thinking`, separate from `message.content`. With a short
`numPredict`, the reasoning eats the whole budget and `message.content` is `""` — the
bot then shrugs for no visible reason.

So every request carries `"think": false`. A model that rejects the field (Ollama
answers HTTP 400 `"…" does not support thinking`, which happens when the config says
`"think": true` on a model without thinking support) is sent once more without it and
is remembered for the rest of the session — one extra round trip, then never again.
`[OllamaChat` shows which state the current model is in, and `[OllamaChat test`
reports a blank answer as a diagnosis rather than an empty line:

    Ollama test result: empty reply — 412 chars went to message.thinking (set "think": false)

### Speed

A 12B model on a gaming PC answers in 1–3 seconds. On a CPU-only machine it can take
20+, which the timeout turns into canned replies — nothing hangs, but you will see
`timed out` in the console. In that case:

- pull a smaller model (`ollama pull gemma4:4b` or similar) and set `model` to it, or
- lower `numPredict` to 60, or
- raise `timeoutSeconds` if you would rather wait than get a shrug.

The first request after a long silence is slower than the rest: that is Ollama loading
the model. `keepAlive` keeps it loaded.

## How it is wired

    PlayerBot.OnSpeech
      └─ BotSpeechResponder.Handle        (range, cooldowns, claims, AFK roles)
           ├─ shop / haggling / WTS / WTB / party / lfg / guild   ← unchanged, first
           ├─ name, question, face-to-face talk
           │    └─ BotOllamaChat.TryReply  ← new: claim, rate limits, build prompt
           │         └─ HTTP POST → Ollama  (off the world thread)
           │              └─ Core.LoopContext.Post → bot.Say  (back on the world thread)
           └─ Reply("respond_name"/"respond_question"/...)  ← the fallback

ModernUO runs the world on one thread, so the request is `async`, the prompt is built
on the world thread before it goes out, and the answer comes back through
`Core.LoopContext` — the engine's own main-thread queue (`Projects/Server/EventLoopTasks.cs`).
Nothing touches a `Mobile` off the world thread. A request that lands after the bot has
died, hidden, logged out or started fighting is dropped silently.

The prompt is the bot's own character sheet: name, class, what it is doing right now
(its behaviour and status line), the town it is in, its guild, its personality traits,
and who is talking to it — plus the rules of the era (short, casual, lowercase, no
asterisks, never mention being a bot) and one line telling it to answer in the
language the player used.

## Korean

Korean reaches this file through the same door as English, with one adjustment worth
knowing: the "a hello is not worth the model" test is a character count for English
(24) and a shape test for Korean, because `여기서 뭐해?` is seven characters and a
complete question. A bare `안녕하세요` still gets the canned hello instantly;
`안녕하세요 대장장이 어디예요` is a sentence and goes to the model. Everything else —
trade, haggling, `WTS`/`WTB`, parties, guild chat — is matched before the model in
Korean exactly as it is in English. The matching itself is described in
[KOREAN.md](KOREAN.md).
