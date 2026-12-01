# Bots that actually talk — local Ollama chat

By default a bot answers the way a player did in 1999: your name gets "yeah?", a
question gets a shrug. That is the right answer most of the time, but ask Tobias what
the dungeon was like and "dunno" is all you will ever get.

This adds a small layer on top: when the canned reply runs out, the line goes to a
language model running on the same PC through [Ollama](https://ollama.com), and the
bot says what it gets back. Everything else stays exactly as it was.

- Trading, haggling, `WTS`/`WTB`, shop prices, party invites, `lfg`, guild group calls
  and every other system command are matched **before** the model is ever consulted.
  Everything else is the model's first: a short `뭐해`, a statement with no question
  mark, a sentence that happens to start with `안녕` — the canned lines below it only
  answer when the model is off, busy or slow.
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
| `minSecondsPerBot` | `3` | per-bot cooldown, so one player cannot farm one bot |
| `maxConcurrentRequests` | `2` | requests in flight at once |
| `minSecondsBetweenCalls` | `1.5` | global spacing between requests |
| `maxCallsPerMinute` | `12` | bank-full-of-players ceiling; past it you get shrugs |
| `maxReplyChars` | `240` | one overhead line, not a paragraph |
| `temperature` | `0.8` | how loose the answers are |
| `numPredict` | `200` | token cap per answer — the single biggest lever on latency |
| `think` | `false` | ask the model not to spend its budget on a reasoning trace |
| `keepAlive` | `"10m"` | how long Ollama keeps the model in VRAM between lines |
| `logToConsole` | `true` | the `[ollama]` lines |
| `guildChatCooldownSeconds` | `5` | how long a guild goes quiet after its elder answers in guild chat |
| `guildSageName` | `""` | pin the guild elder to the bot whose name contains this |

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

## Guildmates answer differently

A bot that shares a **real guild** with the player talking to it (the same
`Server.Guilds.Guild`, not just a `[TAG]` name suffix) is not the stranger at the
bank:

- it answers from 6 tiles further out (range 10 → 16), so it still hears you across
the bank floor or a dungeon room;
- its per-bot cooldown is shorter (3s → 2s), because you actually talk to the people
you play with;
- it remembers **15 exchanges** instead of 4, for 45 minutes instead of 10, so a
conversation picks up where it stopped;
- its prompt says so: same guild, hunted together, old friends, "warm, a little
teasing, no ceremony".

Nothing else changes — trade, shops, parties and every other command are still
matched before the model, and with Ollama off a guildmate shrugs exactly like before.

## The guild's elder: one bot answers in guild chat

Guild chat is a channel, and a shard with a hundred guild bots would answer one
question with twenty lines. So guild talk that is real conversation — a question, a
`뭐해`, a sentence nobody's keyword list was written for — goes to the guild's owned
elder, before the fixed status lines and the canned hellos:

- **exactly one bot answers**, and always the same one. `guildSageName` in
  `config.json` pins it; otherwise a bot named **Jerry** or **제리** is picked,
  otherwise the most senior **mage** (healer, bard, crafter after that), with the
  lowest serial settling a tie. Same guild, same sage, across restarts.
- **once per utterance, then quiet**: `guildChatCooldownSeconds` (5s by default)
  after an answer, so the channel never becomes a wall of bot text. Other guilds
  have their own clock.
- **noise is ignored**: a laugh (`ㅋㅋㅋ`, `hahaha`) or an agreement (`ㅇㅇ`, `ok`)
  is not a conversation, and neither is a single character; two characters of real
  content are, question mark or not. A bare `안녕` keeps its canned hello.
- **a rally still wins**: `파티 구함`, and a "yeah" to a bot's call, are actions and
  are handled before the elder is asked, because somebody actually walks.
- **the answer comes from a note**: `Distribution/Data/OllamaChat/t2a-guide.txt`.

### t2a-guide.txt — what the elder knows

Written on first start with the T2A basics, and then **yours**: the server reads
the file, never rewrites it. Edit it in any text editor and `[OllamaChat reload`
(or restart) picks the edit up.

It ships with: the era's rules (skill cap 700, stat cap 225, no power scrolls,
no necromancy or paladins, no Trammel, no AOS properties on drops), skill training
routes (taming to Dagger Isle and Delucia, magery/meditation/eval, melee and healing,
bards, blacksmith/tailor/tinker/carpenter, thief skills), the dungeons with their
theme, difficulty and entrance, the town moongates, and how the Lost Lands are actually
reached ("recdu" at the Moonglow mage shop, the Delucia Passage south-west of
Trinsic, "doracron" at a Serpent Pillar) — plus the period rule that nothing is
recalled or gated into or out of the Lost Lands.

A local model with no web access invents things about a 1999 shard. Given this
note, the prompt tells it to answer from the note, say so when the note is silent,
and never invent a skill, spell, dungeon or place — and to refuse the later-era
things (power scrolls, necromancy, Trammel, item properties) as not existing here.

### Naming the elder Jerry

There was no way to name a bot, so one was added:

    [SpawnBot mage grandmaster Jerry

spawns a grandmaster mage called Jerry at your feet. The name is checked against the
live-name registry like every other bot's, so it cannot duplicate one already walking
around. Then recruit it the ordinary way — as guildmaster, stand at your guildstone,
"Recruit someone into the guild", target Jerry — and it walks in a few seconds later
(`BotGuildRecruits` handles the accept a bot cannot click). From then on Jerry is the
guild's elder and answers in guild chat.

`config.json`'s `guildSageName` can pin a different bot instead: any bot whose name
contains that string outranks Jerry, which is handy when you would rather the elder
were the grandmaster mage you already have.

## How it is wired

    PlayerBot.OnSpeech
      └─ BotSpeechResponder.Handle        (range, cooldowns, claims, AFK roles)
           ├─ shop / haggling / WTS / WTB / party / lfg / guild   ← unchanged, first
           ├─ name, then REAL TALK
           │    └─ BotOllamaChat.TryReply  ← claim, rate limits, build prompt
           │         └─ HTTP POST → Ollama  (off the world thread)
           │              └─ Core.LoopContext.Post → bot.Say  (back on the world thread)
           └─ greeting / question / face-to-face  ← the fallback
                └─ Reply("respond_name"/"respond_question"/...)

    DoSpeech(type = Guild)
      └─ BotGuildChat.OnSpeech           (delivers to the guild, blocks the echo)
           ├─ group call / "yeah"        ← actions, first
           ├─ real talk
           │    └─ BotOllamaChat.TryGuildReply   ← one sage, per-guild cooldown
           │         └─ HTTP POST → Ollama (guide in the system prompt)
           │              └─ Core.LoopContext.Post → BotGuildChat.SaySageLine
           └─ status lines / hello       ← the fallback

ModernUO runs the world on one thread, so the request is `async`, the prompt is built
on the world thread before it goes out, and the answer comes back through
`Core.LoopContext` — the engine's own main-thread queue (`Projects/Server/EventLoopTasks.cs`).
Nothing touches a `Mobile` off the world thread. A request that lands after the bot has
died, hidden, logged out or started fighting is dropped silently.

The prompt is the bot's own character sheet and its own body: name, class, what it is
doing right now (its behaviour and status line), the town it is in, its guild, its
personality traits, who is talking to it — plus **how it is doing this second**: hit
points (`HP 62/88 (70%), hurt`), what is actually on it (weapon in hand, shield, pieces
of armour, or nothing at all), and a death within the last hour with the corpse still
out there. That is what stops a bot at full health from claiming it is dying, and a
bot standing naked at the bank from offering to show you its plate.

The talking rules are a list of orders in Korean: always first person (`나`, `내가` —
never its own name in the third person), always Korean 반말 even when spoken to in
English, and never a word about being a bot, an NPC or a model. The example lines in
the prompt are Korean for the same reason.

## Korean

Korean reaches this file through the same door as English, with two things worth
knowing. First, the "a hello is not worth the model" test is a character count for
English (24) and a shape test for Korean, because `여기서 뭐해?` is seven characters and
a complete question. A bare `안녕하세요` still gets the canned hello instantly;
`안녕하세요 대장장이 어디예요` is a sentence and goes to the model. Second, the length
test that used to gate guild chat (a question mark, or eight syllables) is gone: two
syllables of content are enough, so `뭐해`, `렉 걸린다` and `던전 갔었어` are all
conversation now, while `ㅋㅋㅋㅋㅋㅋㅋㅋ` and `ㅇㅇ` are not. Trade, haggling,
`WTS`/`WTB` and parties are still matched before the model in Korean exactly as they
are in English; the guild channel now asks its elder before the canned lines. The
matching itself is described in
[KOREAN.md](KOREAN.md).
