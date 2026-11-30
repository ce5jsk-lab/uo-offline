# Korean input — what the bots understand

Everything the bots react to was written for English, and English marks its
words with spaces. Korean does not: a party invite is `파티하자`, a price
question is `얼마예요?`, and an answer is `할버드 있어요` — noun, particle and
verb in one unbroken string. A matcher looking for a space on both sides of
its phrase sees none of those.

So Korean is matched differently, through one helper file. This page is what
that means in game, and where to add to it.

## The one rule behind it

`playerbots/source/CustomBots/BotKorean.cs`

- **Inside the word, not at its edge.** Keywords are matched against a packed
  form of the line: lowercase, spaces and punctuation dropped. `파티, 하자!`
  and `파티하자` are the same thing to the matcher. Stems are two syllables or
  more, so `팔` never fires on `팔라딘`.
- **Short answers only count alone.** `응`, `네`, `콜`, `ㅇㅇ` mean yes as the
  whole line; inside a longer line (`응급처치 배우러 가자`) they do not.
- **A Korean sentence is shorter.** `여기서 뭐해?` is seven characters and a
  complete question, so the "is this more than a hello?" test counts syllables
  and shape, not characters.

## What is recognised

### Greetings, questions, conversation

    안녕 / 안녕하세요 / 하이 / 하이요 / 반가워요 / 반갑습니다 / 여보세요 / ㅎㅇ
    안녕하세요 대장장이 어디예요        -> the local model answers
    여기서 뭐해 / 오늘 사냥 어때        -> the local model answers
    대장장이 어디 있어                  -> the local model answers
    tobias야 여기서 뭐해                -> Tobias answers (see "names" below)

A hello on its own gets a hello back from the nearest bot — the canned line,
instantly, exactly as `hi` always did. Anything past the hello is a sentence
and goes to Ollama when it is running, with the canned line as the fallback.
Korean is asked without the question mark all the time, so the interrogatives
(`뭐`, `어디`, `누구`, `언제`, `왜`, `어떻게`, `얼마`, `몇`, `어때`, `갈래`,
`알려줘`, …) and the endings (`-까`, `-니`, `-냐`, `-죠`, `-나요`, `-세요`, …)
carry the question instead. See [OLLAMA-CHAT.md](OLLAMA-CHAT.md).

### Party, LFG

    파티 하실분 / 파티 구함 / 파티 모집 / 파티원 구해요   -> nearby free bots answer and join
    같이 사냥 가실분 / 같이 갈 사람 / 동료 구해요           -> same
    파티할래? / 같이 갈래? / 끼워줘 / 데려가 줘 / 합류할게  -> the closest bot answers directly
    응 / 네 / 나도 갈게 / 끼워줘 / 갈게                    -> answering a bot's own call

A shout recruits a few bots; a direct ask is answered by the nearest one
whether or not anyone else joined.

### Trade — selling, haggling, prices

    WTS in Korean:  할버드 팝니다 / 붕대 200개 팔아요 / GM 할버드 5천에 팔아요

    얼마예요? / 가격이 어떻게 되나요 / 시세가 얼마죠 / 몇 골드임?   -> price
    뭐 팔아요? / 뭐 있음 / 무슨 물건 있어요                        -> what's on offer
    할버드 살게요 / 살게 / 삽니다 / 콜 / 오케이 / 좋아             -> deal at the price on the table
    안 살래요 / 너무 비싸요 / 됐어요 / 관둘래요                     -> walk away
    4천 / 3천 / 1만 / 4,500                                        -> an offer

`살래` contains the `살` of `안 살래` (`I won't buy it`), so a negation always
beats an accept — the hawker hears the no.

When a Korean player answers a bot's own `WTB` shout:

    하나 있어요 / 가지고 있어요 / 제가 있어요 / 팔 수 있어요   -> yes, I have one
    할버드 있어요                                            -> yes (goods named)
    있어요                                                   -> not a promise, ignored

### Guild chat

    파티 하실분 / 같이 사냥 가실분 / 모집   -> guildmates rally
    뭐해 / 다들 뭐해 / 어디야               -> a few guildmates say what they are doing
    응 / 나도 갈게 / 갈게 / 끼워줘          -> answering a guildmate's call
    안녕 / 하이 / 반가워                    -> a hello back

## Names

Korean puts its particle straight onto the name: `tobias야 뭐해`, `ulric아 안녕`.
The English whole-word test wanted a space there and read the particle as part
of a word, so the one line that was definitely addressed to that bot was the
one line it ignored. Hangul is a different script and can never be part of a
Latin name, so it now counts as the boundary a space would be.

## Item names

The price table speaks English (`halberd`, `bandages`). A Korean client names
the goods in Korean, and bots were never told what `할버드` is, so a Korean
`WTS` line found no row and priced nothing. `BotKorean` carries a small table
of Korean names → English nouns; the alias is appended to the line, which is
the same trick `hally` → `halberd` already used.

Covered today: reagents (`흑진주`, `인삼`, `만드레이크`, `거미줄`, `유황재`, …),
bulk (`붕대`, `철괴`, `가죽`, `나무판자`, `화살`, …), weapons (`할버드`,
`카타나`, `크로스보우`, `석궁`, `활`, …), armour (`플레이트`, `체인`, `스터드`,
`히터실드`, …) and scrolls.

Client translations differ, so a name that is missing here is missing from the
trade matchers too. Add one row to `Items` in `BotKorean.cs` and it works
everywhere — price band, buyer appetite, and "I have one" — with no other
change.

## Numbers

    5k       English shorthand, unchanged
    3천      3,000      (천 = thousand)
    1만      10,000     (만 = ten thousand)
    3천원    3,000

The scale only counts when nothing word-like follows it: `5천원` is money,
`5만드레이크` is five mandrakes.

## Encoding, and what the server can actually see

Korean arrives in the Unicode speech packet (`0xAD`), which ModernUO decodes
as UTF-16, so Hangul reaches the bots intact; the bots answer in the Unicode
overhead message (`0xAE`) and Hangul shows up overhead the same way. Nothing in
`PlayerBot.OnSpeech` or in `patches/` filters, rewrites or trims speech beyond
the engine's own 128-character line limit.

The one thing that cannot be fixed here: if a client sends Korean in the
legacy ASCII speech packet (`0x03`), its bytes are decoded as Latin-1 before
any of this code runs and the line arrives as mojibake — no matcher can read
it. Configure the client to send Unicode speech (ClassicUO does this by
default) and Korean works end to end.

## Where the Korean lists live

| File | What it holds |
| --- | --- |
| `BotKorean.cs` | the matching rules, greetings, questions, item aliases, money |
| `Behaviors/BotSpeechResponder.cs` | LFG, direct party asks, join answers, name | 
| `Behaviors/BotShopTalk.cs` | price, stock, accept, reject, offers |
| `Behaviors/BotOllamaChat.cs` | when a hello becomes a sentence for the model |
| `BotBuyOffer.cs` | a Korean `WTS` shout |
| `BotWantAd.cs` | answering a bot's `WTB` in Korean |
| `BotGuildChat.cs` | guild rally, what-are-you-doing, yes, hello |
| `BotAppraisal.cs` | hands Korean item names to the price table |

Output lines are the other half: `Distribution/Data/PlayerBotChat/*.txt` —
the chats, the gossip templates — is written in Korean too, in the words
people used in a Korean shard rather than a translation of the English.
See [The spoken lines](#the-spoken-lines) below.

## The spoken lines

Everything the bots *say* comes out of `playerbots/data/PlayerBotChat/`: the
144 category files (`wts`, `lfg`, `combat_actions`, `haggle_*`, …) and the
34 gossip templates under `Gossip/`. Those files are Korean, and the Latin
script that is left in them is deliberate:

- **placeholders** — `{actor} {other} {place} {when} {item} {price} {dest}`
  `{dungeon} {pet} {mat} {count} {name} {short}` — are untouched, only
  reordered into Korean word order. `{place}`, `{item}` and `{dungeon}` still
  fill with the shard's own names (`Britain`, `Despise`, `GM halberd`)
  because that is what the world and the client call them.
- **`bank_actions.txt`** is UO commands spoken aloud (`bank`, `withdraw 1000`,
  `balance`) and `BotBanking` reads them, so they stay English.
- **`wtb.txt`** lines all start with `WTB` — `BotWantAd` picks them by that
  prefix — and the goods are named so the price table still resolves
  (`할버드` goes through the alias table to `halberd`).
- **`shopping.txt`** — `vendor buy` / `vendor sell` are client commands.
- **`emotes.txt`** — `asdf`, `test`, `qwe`, `..` are on purpose. A mistyped
  line in a chat window is the human part.
- **`ghost*.txt`** — half the lines are pre-garbled `OoOoOo`, which is what
  the client shows the living anyway.

When the world has no name to offer, the code that fills the slot speaks
Korean too: `BotEventJournal` turns `the wilderness` / `near a dig site` /
`the Britain docks` into `야생` / `발굴지 근처` / `Britain 부두` and `{when}`
into `방금`, `아까`, `한참 전에`.
