// =========================================================================
// BotSpeechResponder.cs — bots answer when a real player talks to them.
//
// The single loudest "that's an NPC" tell is a "player" who ignores you.
// This hooks PlayerBot.OnSpeech (the same per-listener pipeline vendors
// use) and gives bots the minimal, human response surface:
//
//   - say a bot's NAME nearby      → it turns and answers ("yeah?")
//   - greet within earshot         → the CLOSEST bot greets back ("sup")
//   - ask a question close by      → a shrug ("dunno", "no idea m8")
//   - say anything in its face     → sometimes "what" / "hm?" — and
//     sometimes it just ignores you, which is also exactly what a real
//     player did
//   - shout WTS across the bank    → a bot with coin walks over to haggle
//     for it (BotBuyOffer), which is the one branch that deliberately
//     reaches past talking range, because shouting is the point
//   - answer a bot's own WTB shout → "i have one" starts the same
//     negotiation from the other end (BotWantAd)
//
// Hard rules: only REAL players trigger it (a PlayerBot speaker never
// does — no bot-to-bot echo loops), per-bot cooldowns stop farming, the
// bank's AFK/macro roles stay silent (they're "away"), and replies come
// after a short typing delay, not instantly.
//
// Where the canned lines run out, BotOllamaChat takes over: a named bot, a
// question, or a sentence said in someone's face is offered to a local
// Ollama model first, and the lines in this file are the answer when it is
// off or unreachable. Trading, haggling, WTB/WTS, parties and shop talk are
// matched ABOVE that hand-off, so a system command never goes to a model.
//
// "First" is literal since the chat-first rework: any line that is real
// talk — two letters of content, not a laugh — is offered to the model
// before the greeting, question and face-to-face branches below, not after
// them. Those branches only answer when the model is off, busy or slow, so
// a player talking to a bot gets the model's answer instead of a keyword's.
//
// Korean is read by the same branches. It is typed differently — particles
// welded to the word ("파티하자", "얼마예요"), a whole question in seven
// characters — so the Korean keyword lists below are matched inside the
// word through BotKorean rather than at a space boundary, and the hello
// that turns into a conversation is measured in syllables, not characters.
// =========================================================================

using System;
using System.Collections.Generic;
using Server;
using Server.Mobiles;

namespace Server.CustomBots
{
    public static class BotSpeechResponder
    {
        private const int NameRange = 10;  // your name carries across a room
        private const int GreetRange = 5;  // "hi" only lands close by
        private const int CloseRange = 2;  // talking right in someone's face

        private static readonly Dictionary<Serial, DateTime> _cooldowns = new();

        // Name-mentions cut through the general cooldown — you answer to
        // your NAME even if you just spoke — but keep their own short
        // guard so "thorgil thorgil thorgil" can't farm chatter.
        private static readonly Dictionary<Serial, DateTime> _lastReplyAt = new();
        private static readonly TimeSpan NameReplyGuard = TimeSpan.FromSeconds(15);

        // One reply per utterance. Every listener's OnSpeech runs in the
        // same pass, so distance checks alone can't stop a chorus (ties +
        // same-pass cooldowns poison the "am I closest" logic). The first
        // bot that decides to answer CLAIMS the utterance; the rest let it
        // stand. Name-mentions override a generic claim — "hey Tobias"
        // belongs to Tobias no matter who spoke up first.
        private static Serial _claimSpeaker;
        private static string _claimText;
        private static DateTime _claimAt;

        internal static bool Claimed(Mobile speaker, string text) =>
            _claimSpeaker == speaker.Serial && _claimText == text &&
            Core.Now - _claimAt < TimeSpan.FromSeconds(2);

        internal static void Claim(Mobile speaker, string text)
        {
            _claimSpeaker = speaker.Serial;
            _claimText = text;
            _claimAt = Core.Now;
        }

        private static readonly string[] Greetings =
        {
            "hi", "hello", "hey", "heya", "hiya", "yo", "sup", "hail", "oi",
            "greetings", "wassup", "o/", "ello", "hey there",
        };

        private static readonly string[] QuestionStarts =
        {
            "who", "what", "where", "when", "why", "how", "anyone", "any1",
            "can", "does", "do", "is", "are", "u know", "you know",
        };

        // A player recruiting out loud ("lfg despise", "anyone want to
        // hunt?") — nearby bots that are free answer AND join.
        private static readonly string[] LfgPhrases =
        {
            "lfg", "lf group", "looking for group", "anyone want to hunt",
            "who wants to hunt", "anyone wanna hunt", "forming a group",
            "forming group", "need a group",
        };

        // Korean recruits the same way, and without the spaces: "파티
        // 하실분", "같이 사냥 가실분", "동료 구해요". Matched inside the
        // packed line (BotKorean), which is why "파티구함" covers "파티
        // 구함" and "파티구해요". Deliberately no bare "파티": that word
        // opens a direct ask too ("파티할래?"), and a shout branch that
        // swallows it leaves the ask unanswered when its die roll fails.
        private static readonly string[] KoreanLfg =
        {
            "파티구", "파티모집", "파티하실", "파티할사람", "파티원", "파티찾",
            "팟구", "팟모집", "팟하실",
            "모집", "구해요", "구합니다", "구함", "동료구", "인원구",
            "같이사냥하실", "같이사냥갈", "같이갈사람", "같이하실", "같이할사람",
            "함께하실", "함께갈사람", "던전가실", "사냥가실", "사냥하실",
            "사냥갈사람", "사냥할사람",
        };

        // A player asking the bot in front of them directly.
        private static readonly string[] GroupAskPhrases =
        {
            "wanna group", "want to group", "wanna form a group",
            "want to form a group", "form a group", "group up", "party up",
            "wanna hunt", "want to hunt", "join me", "join my party",
            "come hunt", "come with me", "wanna party",
        };

        // The same ask in Korean: "파티할래?", "같이 갈래?", "끼워줘".
        // These are answered by the closest bot whether or not the shout
        // branch above decided to recruit a group, because being asked
        // directly is not a roll of the dice.
        private static readonly string[] KoreanGroupAsk =
        {
            "파티하자", "파티할", "파티해", "파티하실", "팟하",
            "같이가", "같이갈", "같이하", "같이할", "함께가", "함께하",
            "끼워", "데려가", "데리러", "합류", "초대", "동행",
        };

        // A player answering a bot's OWN recruiting shout.
        private static readonly string[] JoinPhrases =
        {
            "me", "me too", "im in", "i'm in", "inv", "inv me", "invite me",
            "count me in", "ill come", "i'll come", "sure",
        };

        // Korean answers to the same shout. The short ones only count when
        // they ARE the line ("응", not "응급처치"); the rest are stems.
        private static readonly string[] KoreanJoinOnly =
        {
            "응", "네", "넵", "예", "콜", "좋아", "좋아요", "그래", "가자", "감",
            "나도", "저도", "오케이", "오키", "ㅇㅇ", "ㅇㅋ", "ㄱㄱ",
        };

        private static readonly string[] KoreanJoinSaid =
        {
            "나도갈", "나도낄", "저도갈", "끼워줘", "끼워주", "갈게", "갈께",
            "가겠", "참가", "합류", "초대해", "불러줘", "데려가",
        };

        // One LFG shout recruits at most this many bots.
        private const int LfgJoinBudget = 3;
        private static Serial _lfgSpeaker;
        private static DateTime _lfgAt;
        private static int _lfgJoins;

        public static void Handle(PlayerBot bot, SpeechEventArgs e)
        {
            var speaker = e?.Mobile;
            if (bot == null || bot.Deleted || speaker == null || speaker.Deleted)
            {
                return;
            }

            // Real players only. A PlayerBot speaker must never trigger a
            // reply — that's an echo chamber waiting to happen.
            if (!speaker.Player || speaker is PlayerBot)
            {
                return;
            }

            if (!bot.Alive || bot.Hidden || bot.LoggingOut ||
                bot.Combatant != null || bot.Map != speaker.Map ||
                string.IsNullOrWhiteSpace(e.Speech))
            {
                return;
            }

            // The bank's AFK and macro crowd is away from the keyboard —
            // silence IS their answer.
            if (bot.Behavior is BankSitterBehavior bs &&
                bs.Role is BankSitterBehavior.BankRole.Afk
                        or BankSitterBehavior.BankRole.ResistMacro
                        or BankSitterBehavior.BankRole.HidingMacro
                        or BankSitterBehavior.BankRole.StealthMacro)
            {
                return;
            }

            int dist = Cheby(bot.Location, speaker.Location);

            // -1. The player is SELLING. A WTS shout is meant to carry
            // across the bank floor, which is further than anyone talks, so
            // it gets looked at before the talking-range gate below.
            if (dist <= BotBuyOffer.ShoutRange)
            {
                var shout = e.Speech.Trim().ToLowerInvariant();

                if (!Claimed(speaker, shout))
                {
                    // Mid-haggle with this player already? Then their words
                    // belong to that negotiation and nothing else.
                    if (BotBuyOffer.HandleSpeech(bot, speaker, shout, dist))
                    {
                        Claim(speaker, shout);
                        SetCooldown(bot, TimeSpan.FromSeconds(6));
                        return;
                    }

                    // "i have one" — answering this bot's own WTB shout.
                    if (BotWantAd.Answered(bot, speaker, shout, dist))
                    {
                        Claim(speaker, shout);
                        SetCooldown(bot, TimeSpan.FromSeconds(20));
                        return;
                    }

                    // "WTS GM halberd 5k" — one bot crosses the floor.
                    if (BotBuyOffer.Notice(bot, speaker, shout, dist))
                    {
                        Claim(speaker, shout);
                        SetCooldown(bot, TimeSpan.FromSeconds(20));
                        return;
                    }
                }
            }

            if (dist > NameRange)
            {
                return;
            }

            var lower = e.Speech.Trim().ToLowerInvariant();

            // 0. Shop talk, before anything else. A hawker holding real
            // stock and a player standing in front of it asking a price is
            // the most specific thing that can be happening, and it must
            // beat the name-mention branch — "ulric how much for the
            // halberd" is a question about a halberd, not a roll call.
            if (!Claimed(speaker, lower) && dist <= BotShopTalk.TalkRange &&
                BotShopTalk.Handle(bot, speaker, lower, dist))
            {
                Claim(speaker, lower);
                SetCooldown(bot, TimeSpan.FromSeconds(6));
                return;
            }

            // 1. My name? That always gets a turn and an answer — even if
            // someone else already piped up, and even mid-cooldown (its
            // own short guard applies instead). A name + group ask
            // ("garrick wanna hunt?") is a direct recruitment.
            // A Korean line puts its particle on the name ("tobias야 뭐해"),
            // which BotKorean reads as the boundary an English space is.
            if (BotKorean.ContainsName(lower, FirstName(bot.Name)))
            {
                if (!_lastReplyAt.TryGetValue(bot.Serial, out var last) ||
                    Core.Now - last >= NameReplyGuard)
                {
                    if (MatchesAny(lower, GroupAskPhrases) ||
                        BotKorean.Says(lower, KoreanGroupAsk))
                    {
                        Claim(speaker, lower);
                        AnswerGroupAsk(bot, speaker);
                    }
                    // A name plus a real sentence is a conversation, which is
                    // what the local model is for. It claims the utterance
                    // itself when it takes it; otherwise the canned "yeah?"
                    // still answers.
                    else if (!BotOllamaChat.TryReply(
                                 bot, speaker, e.Speech, lower, dist, "respond_name"))
                    {
                        Claim(speaker, lower);
                        Reply(bot, speaker, "respond_name");
                    }
                }
                return;
            }

            // 2. Answering a recruiting hunt leader: the player says "me"
            // near a bot mustering its own dungeon run — the leader sends
            // a REAL party invite and the player taps accept.
            if (dist <= GreetRange && IsJoinPhrase(lower) &&
                BotPlayerParty.IsRecruitingHuntLeader(bot))
            {
                if (!Claimed(speaker, lower))
                {
                    Claim(speaker, lower);
                    SetCooldown(bot, TimeSpan.FromSeconds(10));
                    BotPlayerParty.InvitePlayerToHunt(bot, speaker);
                }
                return;
            }

            // 3. A player's LFG shout: free bots nearby answer and join —
            // a few of them, staggered, never a whole plaza.
            if (dist <= NameRange &&
                (MatchesAny(lower, LfgPhrases) || BotKorean.Says(lower, KoreanLfg)))
            {
                if (_lfgSpeaker != speaker.Serial || Core.Now - _lfgAt > TimeSpan.FromSeconds(8))
                {
                    _lfgSpeaker = speaker.Serial;
                    _lfgAt = Core.Now;
                    _lfgJoins = 0;
                }
                if (_lfgJoins >= LfgJoinBudget || OnCooldown(bot) ||
                    !BotPlayerParty.CanJoin(bot, out _) ||
                    Utility.RandomDouble() > 0.55)
                {
                    return;
                }
                if (BotPlayerParty.TryRecruitToPlayer(
                        speaker, bot, 1.0 + _lfgJoins * 1.6 + Utility.RandomDouble()))
                {
                    _lfgJoins++;
                    SetCooldown(bot, TimeSpan.FromSeconds(30));
                }
                return;
            }

            // 4. A direct "wanna group?" to whoever's closest.
            if (dist <= GreetRange &&
                (MatchesAny(lower, GroupAskPhrases) || BotKorean.Says(lower, KoreanGroupAsk)))
            {
                if (!Claimed(speaker, lower) && ClosestEligible(bot, speaker, dist))
                {
                    Claim(speaker, lower);
                    AnswerGroupAsk(bot, speaker);
                }
                return;
            }

            if (OnCooldown(bot))
            {
                return;
            }

            if (Claimed(speaker, lower))
            {
                return; // someone already answered (or the room chose not to)
            }

            // 5. Real talk, before any of the fixed lines below.
            //
            // The branches that follow are the 1999 surface — a hello gets
            // "sup", a question gets a shrug, a name gets "yeah?" — and they
            // used to decide first: a sentence that happened to start with
            // 안녕, or that landed on a question mark, was answered from the
            // canned corpus even with the model running and holding a real
            // answer. So the model is asked HERE, ahead of all of them, for
            // anything that is actually something said to this bot: two
            // letters of content, in either language, a laugh or an "ㅇㅇ"
            // excepted (BotOllamaChat.WorthAnswering).
            //
            // What still runs before the model is what DOES something
            // rather than says something: a trade, a shop price, a party
            // invite, an LFG recruit, a name called out. Those are above.
            // And everything below is unchanged when the model is off, busy
            // or slow — it is the same fallback it always was.
            if (dist <= GreetRange && ClosestEligible(bot, speaker, dist) &&
                BotOllamaChat.WorthAnswering(lower) &&
                BotOllamaChat.TryReply(bot, speaker, e.Speech, lower, dist, "respond_what"))
            {
                return;
            }

            if (dist <= GreetRange && IsGreeting(lower))
            {
                if (ClosestEligible(bot, speaker, dist))
                {
                    // A plain "hi" gets an instant "hi" back — the model
                    // was asked above, and passed on a hello on purpose.
                    // "hey, where's the forge from here?" never gets here:
                    // it went to the model two dozen lines up.
                    Claim(speaker, lower);
                    // A bank "hi" going unanswered is period-accurate too.
                    if (Utility.RandomDouble() < 0.65)
                    {
                        Reply(bot, speaker, "respond_greet");
                    }
                }
                return;
            }

            if (dist <= GreetRange && LooksLikeQuestion(lower))
            {
                if (ClosestEligible(bot, speaker, dist))
                {
                    // The model had its turn above; this is the shrug that
                    // lands when Ollama is off or out of reach.
                    Claim(speaker, lower);
                    if (Utility.RandomDouble() < 0.75)
                    {
                        Reply(bot, speaker, "respond_question");
                    }
                }
                return;
            }

            // 6. Said something else right in my face. Sometimes "what",
            // sometimes pointedly nothing — both are human.
            if (dist <= CloseRange && ClosestEligible(bot, speaker, dist))
            {
                Claim(speaker, lower);
                if (Utility.RandomDouble() < 0.45)
                {
                    Reply(bot, speaker, "respond_what");
                }
                else
                {
                    SetCooldown(bot, TimeSpan.FromSeconds(20));
                }
            }
        }

        // -------------------------------------------------------------------
        // Face the speaker, then answer after a human typing delay.
        // -------------------------------------------------------------------
        private static void Reply(PlayerBot bot, Mobile speaker, string category)
        {
            var line = ChatLibrary.PickRandom(category);
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            SetCooldown(bot, TimeSpan.FromSeconds(Utility.RandomMinMax(45, 120)));
            if (_lastReplyAt.Count > 2000)
            {
                _lastReplyAt.Clear();
            }
            _lastReplyAt[bot.Serial] = Core.Now;

            var d = bot.GetDirectionTo(speaker);
            if (bot.Direction != d)
            {
                bot.Direction = d;
            }

            double delay = 0.9 + Utility.RandomDouble() * 1.2 +
                           Math.Min(line.Length * 0.04, 1.2);
            Timer.DelayCall(TimeSpan.FromSeconds(delay), () =>
            {
                if (bot.Deleted || !bot.Alive || bot.Hidden || speaker.Deleted)
                {
                    return;
                }
                bot.Say(line);
                Console.WriteLine(
                    $"[speech] {bot.Name} answers {speaker.Name}: {line}");
            });
        }

        // Am I the closest eligible bot to the speaker? Keeps a "hi" from
        // turning six heads at once — one person answers, like a real room.
        private static bool ClosestEligible(PlayerBot bot, Mobile speaker, int myDist)
        {
            foreach (var m in speaker.Map.GetMobilesInRange(speaker.Location, GreetRange))
            {
                if (m == bot || m is not PlayerBot other || other.Deleted ||
                    !other.Alive || other.Hidden || other.LoggingOut ||
                    other.Combatant != null || OnCooldown(other))
                {
                    continue;
                }
                if (other.Behavior is BankSitterBehavior obs &&
                    obs.Role is BankSitterBehavior.BankRole.Afk
                             or BankSitterBehavior.BankRole.ResistMacro
                             or BankSitterBehavior.BankRole.HidingMacro
                             or BankSitterBehavior.BankRole.StealthMacro)
                {
                    continue;
                }
                int d = Cheby(other.Location, speaker.Location);
                if (d < myDist)
                {
                    return false;
                }
            }
            return true;
        }

        // A free bot says yes and joins (the "im in" comes from the
        // invite-accept path); a busy one explains itself.
        private static void AnswerGroupAsk(PlayerBot bot, Mobile speaker)
        {
            if (BotPlayerParty.CanJoin(bot, out var declineLine))
            {
                SetCooldown(bot, TimeSpan.FromSeconds(20));
                BotPlayerParty.TryRecruitToPlayer(speaker, bot, 0.8);
            }
            else
            {
                SetCooldown(bot, TimeSpan.FromSeconds(20));
                var d = bot.GetDirectionTo(speaker);
                if (bot.Direction != d)
                {
                    bot.Direction = d;
                }
                Timer.DelayCall(TimeSpan.FromSeconds(1.0 + Utility.RandomDouble()), () =>
                {
                    if (!bot.Deleted && bot.Alive && !string.IsNullOrEmpty(declineLine))
                    {
                        bot.Say(declineLine);
                    }
                });
            }
        }

        private static bool MatchesAny(string lower, string[] phrases)
        {
            foreach (var p in phrases)
            {
                if (lower.Contains(p))
                {
                    return true;
                }
            }
            return false;
        }

        // Answering a recruiting shout. Space-bounded like the shop matcher,
        // and it had the same hole: "me!" and "im in!" and "sure." are how
        // people actually answer, and all three were being ignored.
        public static bool IsJoinPhrase(string lower)
        {
            if (BotKorean.Says(lower, KoreanJoinSaid) ||
                BotKorean.SaysOnly(lower, KoreanJoinOnly))
            {
                return true;
            }

            lower = BotAppraisal.Spaced(lower);

            foreach (var p in JoinPhrases)
            {
                if (lower == p || lower.StartsWith(p + " ") || lower.EndsWith(" " + p))
                {
                    return true;
                }
            }
            return false;
        }

        // Internal, not private: BotOllamaChat asks this to tell a bare
        // hello (which the canned reply owns) from a hello plus a sentence
        // (which the model should answer).
        internal static bool IsGreeting(string lower)
        {
            if (BotKorean.IsGreeting(lower))
            {
                return true;
            }

            foreach (var g in Greetings)
            {
                if (lower == g || lower.StartsWith(g + " ") || lower.StartsWith(g + ","))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool LooksLikeQuestion(string lower)
        {
            if (lower.EndsWith("?"))
            {
                return true;
            }

            // Korean asks without the mark: "여기서 뭐해", "대장장이 어디 있어".
            if (BotKorean.HasHangul(lower) && BotKorean.Asks(lower))
            {
                return true;
            }

            foreach (var q in QuestionStarts)
            {
                if (lower.StartsWith(q + " "))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FirstName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "";
            }
            int sp = name.IndexOf(' ');
            return (sp > 0 ? name[..sp] : name).ToLowerInvariant();
        }

        // Whole-word matching lives in BotKorean.ContainsName: a name said in
        // Korean carries its particle ("tobias야"), so the boundary test has
        // to count Hangul as the space it is. The English rule it replaced —
        // !char.IsLetter on both sides — read that particle as part of a
        // word and dropped the one line that was addressed to the bot.

        private static bool OnCooldown(PlayerBot bot) =>
            _cooldowns.TryGetValue(bot.Serial, out var until) && Core.Now < until;

        internal static void SetCooldown(PlayerBot bot, TimeSpan span)
        {
            if (_cooldowns.Count > 2000)
            {
                _cooldowns.Clear();
            }
            _cooldowns[bot.Serial] = Core.Now + span;
        }

        private static int Cheby(Point3D a, Point3D b)
        {
            int dx = Math.Abs(a.X - b.X);
            int dy = Math.Abs(a.Y - b.Y);
            return dx > dy ? dx : dy;
        }
    }
}
