// =========================================================================
// BotShopTalk.cs — haggling with a real player, out loud.
//
// A hawker shouts "WTS GM halberd 5k". The player who walks over gets the
// conversation that shout implies, typed the way it was typed in 1999:
//
//   you: how much for the halberd
//   Ulric: 5k
//   you: 3500?
//   Ulric: cant do that. 4400
//   you: 4k?
//   Ulric: 4k and its yours
//   you: k
//   Ulric: drop the gold on me
//   [drag 4000 gold onto Ulric -> the trade window opens]
//
// The numbers are not decoration. BotShop.Consider runs the same
// arithmetic for a player as it does for a bot buyer, against the same
// asking price and the same hidden floor, and the price that comes out is
// the price the trade window will hold the player to.
//
// This hangs off BotSpeechResponder, which owns the "one bot answers"
// claim and the per-bot cooldowns.
// =========================================================================

using System;
using Server;
using Server.Items;

namespace Server.CustomBots
{
    public static class BotShopTalk
    {
        // Shop talk is a face-to-face thing. Shouting a number across the
        // bank at nobody in particular shouldn't buy you a halberd.
        public const int TalkRange = 6;

        private static readonly string[] PriceAsks =
        {
            "how much", "howmuch", "hm?", "hm", "price", "how much for",
            "whats the price", "what's the price", "wat price", "how much is",
            "cost", "how much u want", "how much you want", "hw much",
        };

        // Unambiguous even from a stranger: nobody says "ill take it" to
        // someone they aren't buying from.
        private static readonly string[] StrongAccepts =
        {
            "ill take it", "i'll take it", "ill take", "take it", "deal",
            "sold", "ill buy", "i'll buy", "ill buy it", "gimme", "give me",
        };

        // Ordinary words that only mean "yes, sold" INSIDE a negotiation.
        // Un-gated, these hijacked everything else a player says near a
        // bank: "sure" is how you accept a party invite, "ok" is how you
        // answer anyone, and a hawker would have swallowed both.
        private static readonly string[] WeakAccepts =
        {
            "ok", "k", "kk", "fine", "done", "yes", "ya", "yea", "yeah",
            "sure", "aight", "ill take that", "buy",
        };

        private static readonly string[] StrongRejects =
        {
            "nvm", "nevermind", "never mind", "no thanks", "no thx", "nty",
            "too much", "to much", "too expensive", "forget it", "not worth",
        };

        private static readonly string[] WeakRejects =
        {
            "no", "nah", "pass", "lol no", "meh",
        };

        private static readonly string[] StockAsks =
        {
            "what are you selling", "what r u selling", "whatcha selling",
            "what do you have", "what do u have", "what u got", "what you got",
            "wat u got", "selling", "wts?", "what are u selling",
        };

        // ---- Korean ---------------------------------------------------------
        //
        // The same haggle, typed the way Korean types it: one unbroken word
        // with the particle and the verb welded on — "얼마예요?", "할버드
        // 살게요". Every list below is matched inside the packed line
        // (BotKorean), so a space where a Korean player put none does not
        // hide the phrase the way an English word boundary would.
        //
        // Bare "삽니다" (I buy) is deliberately an ACCEPT rather than a
        // stock question: said to a hawker it means "sell it to me", and
        // the answer it gets is the price and the handshake.
        private static readonly string[] KoreanPriceAsks =
        {
            "얼마", "가격", "시세", "몇전", "몇골드", "몇금", "값",
            "어케팜", "어떻게팜", "어떻게파", "어케파",
        };

        private static readonly string[] KoreanStockAsks =
        {
            "뭐팔", "뭘팔", "뭐파", "뭘파", "무슨물건", "물건뭐", "뭐있",
            "뭐가있", "파는거", "파는것", "재고", "구입", "사고싶", "사고싶어",
        };

        // Multi-syllable "yes, sold" — safe anywhere near a seller.
        private static readonly string[] KoreanAcceptSaid =
        {
            "살게", "살께", "살래", "살테", "사겠", "사요", "삽니다", "삼니다",
            "줄게", "줄께", "가져갈", "구매", "살수있",
        };

        // Short answers that only mean "sold" when they ARE the line: "콜"
        // is yes, "콜라" is not.
        private static readonly string[] KoreanAcceptOnly =
        {
            "콜", "오케이", "오키", "ㅇㅋ", "ㄱㄱ", "좋아", "좋아요", "그래", "네",
        };

        private static readonly string[] KoreanRejectSaid =
        {
            "안살", "안사", "못사", "비싸", "비쌈", "됐어", "됐습니다", "됐음",
            "됐다", "관둘", "그만", "다른데", "안할", "싫어", "싫습니다",
        };

        private static readonly string[] KoreanRejectOnly =
        {
            "아니", "아니요", "패스", "나중에",
        };

        // A "yes" that also carries one of these is not a yes. Korean says
        // "안 살래" (I won't buy it), which contains "살래" — without this,
        // the accept test below would shake hands with it.
        private static readonly string[] KoreanNegations =
        {
            "안살", "안사", "못사", "안삼", "싫", "안할", "안삽니다", "안살게",
        };

        // -----------------------------------------------------------------
        // Returns true when this utterance was shop talk and got handled —
        // the caller then stops, so the generic "dunno" shrug never lands
        // on top of a price quote.
        // -----------------------------------------------------------------
        public static bool Handle(PlayerBot bot, Mobile speaker, string lower, int dist)
        {
            if (dist > TalkRange || string.IsNullOrEmpty(lower))
            {
                return false;
            }

            var stock = BotShop.StockOf(bot);
            if (stock == null)
            {
                return false;
            }

            // Two hawkers side by side both hear "how much". The nearer one
            // answers. Comparing only against other SELLERS on purpose: an
            // ordinary bot standing closer shouldn't be able to intercept a
            // price question and shrug at it.
            if (!IsClosestSeller(bot, speaker, dist))
            {
                return false;
            }

            // Strip the bot's own name so "ulric how much" reads the same
            // as "how much" — people address the seller by name constantly.
            lower = StripName(lower, bot.Name);

            // Already shaken on a price? Then everything is about payment.
            int agreed = BotShop.AgreedPriceFor(stock, speaker.Serial);

            if (MatchesAny(lower, StockAsks) || BotKorean.Says(lower, KoreanStockAsks))
            {
                Reply(bot, speaker, "shop_stock", stock, stock.Asking);
                return true;
            }

            // An explicit "I am buying it" is answered with the handshake,
            // not with a price list: "할버드 살게요" is a done deal, not a
            // question about the halberd, and quoting the price back at it
            // reads like a hawker who was not listening. Placed above the
            // goods branch for that reason — and skipped when a number is in
            // the line, because "할버드 4천에 살게" is a bid, not a yes.
            if (SaysBuying(lower) && ParseGold(lower) == 0)
            {
                AcceptDeal(bot, speaker, stock, agreed);
                return true;
            }

            if (MatchesAny(lower, PriceAsks) || BotKorean.Says(lower, KoreanPriceAsks) ||
                MentionsGoods(lower, stock))
            {
                // Naming the goods with a number in the same breath is an
                // offer, not a question: "3k for the halberd".
                int inline = ParseGold(lower);
                if (inline > 0)
                {
                    return Offer(bot, speaker, stock, inline);
                }

                Reply(bot, speaker, agreed > 0 ? "shop_agreed" : "shop_price",
                    stock, agreed > 0 ? agreed : stock.Asking);
                return true;
            }

            // Vague words only count once this player has actually been
            // talking to this seller.
            bool engaged = agreed > 0 || BotShop.HasSession(stock, speaker.Serial);

            if (ReadsAsAccept(lower, engaged))
            {
                AcceptDeal(bot, speaker, stock, agreed);
                return true;
            }

            if (ReadsAsReject(lower, engaged))
            {
                Reply(bot, speaker, "shop_nodeal", stock, stock.Asking);
                return true;
            }

            // A bare number is an offer — but only from someone already in
            // the conversation. Shouting "5k" across a bank at nobody is
            // how people talked, and it shouldn't bind you to a halberd.
            int bare = ParseBareGold(lower);
            if (bare > 0 && engaged)
            {
                return Offer(bot, speaker, stock, bare);
            }

            return false;
        }

        // Shaking hands. The price is the one already on the table: the
        // number this buyer and this seller settled on, or the last number
        // the SELLER named (its counter), or the asking price if neither.
        //
        // Falling back to Asking charged a buyer full price for a deal they
        // had just been offered cheaper, and the only symptom was the bot
        // standing at the trade window refusing to accept coin that looked
        // like exactly what was agreed.
        private static void AcceptDeal(PlayerBot bot, Mobile speaker, ShopStock stock, int agreed)
        {
            int quoted = BotShop.LastQuoteFor(stock, speaker.Serial);
            int price = agreed > 0 ? agreed
                      : quoted > 0 ? quoted
                      : stock.Asking;
            BotShop.Agree(stock, speaker.Serial, price);
            Reply(bot, speaker, "shop_paynow", stock, price);
        }

        // The unambiguous half of "yes" — "ill take it", "할버드 살게요",
        // "삽니다" — as opposed to the words that only mean yes mid-haggle
        // ("ok", "콜"). Korean says no with the same syllables it says yes
        // ("안 살래요"), so a negation vetoes it.
        private static bool SaysBuying(string lower) =>
            (MatchesAny(lower, StrongAccepts) || BotKorean.Says(lower, KoreanAcceptSaid)) &&
            !BotKorean.Says(lower, KoreanNegations);

        // Does this read as "yes, sold" / "no thanks"? `engaged` is whether
        // this player is already mid-conversation with this seller: the
        // vague words ("ok", "sure", "no") only count once they are, or a
        // hawker swallows every "sure" said anywhere near a bank.
        //
        // Public and pure so the phrase rules can be tested without
        // standing a hawker up at a bank.
        public static bool ReadsAsAccept(string lower, bool engaged) =>
            MatchesAny(lower, StrongAccepts) ||
            (engaged && MatchesAny(lower, WeakAccepts)) ||
            KoreanAccepts(lower, engaged);

        public static bool ReadsAsReject(string lower, bool engaged) =>
            MatchesAny(lower, StrongRejects) ||
            (engaged && MatchesAny(lower, WeakRejects)) ||
            BotKorean.Says(lower, KoreanRejectSaid) ||
            BotKorean.SaysOnly(lower, KoreanRejectOnly);

        // Korean yes. "살게요" is unambiguous on its own; the one-word
        // answers ("콜", "좋아") only count once this player is already
        // haggling with this seller, exactly like the English "ok". And
        // "안 살래요" is the same syllables refusing, so a negation vetoes
        // the accept.
        private static bool KoreanAccepts(string lower, bool engaged) =>
            (BotKorean.Says(lower, KoreanAcceptSaid) ||
             (engaged && BotKorean.SaysOnly(lower, KoreanAcceptOnly))) &&
            !BotKorean.Says(lower, KoreanNegations);

        // -----------------------------------------------------------------
        private static bool Offer(PlayerBot bot, Mobile speaker, ShopStock stock, int offer)
        {
            var result = BotShop.Consider(stock, speaker.Serial, offer, out int counter);

            switch (result)
            {
                case BotShop.HaggleResult.Accepted:
                    Reply(bot, speaker, "shop_deal", stock, counter);
                    // Follow the handshake with where to put the money.
                    Nudge(bot, speaker, stock, counter);
                    return true;

                case BotShop.HaggleResult.Insulted:
                    Reply(bot, speaker, "shop_insult", stock, stock.Asking);
                    return true;

                case BotShop.HaggleResult.Refused:
                    Reply(bot, speaker, "shop_final", stock, counter);
                    return true;

                default:
                    Reply(bot, speaker,
                        stock.Temper == HaggleTemper.Firm && Utility.RandomBool()
                            ? "shop_firm"
                            : "shop_counter",
                        stock, counter);
                    return true;
            }
        }

        // "drop the gold on me" — the only instruction a player needs,
        // because dragging coin onto the seller IS the trade.
        private static void Nudge(PlayerBot bot, Mobile speaker, ShopStock stock, int price)
        {
            var line = ChatLibrary.PickRandom("shop_paynow");
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            line = Fill(line, stock, price);
            Timer.DelayCall(TimeSpan.FromSeconds(2.2 + Utility.RandomDouble()), () =>
            {
                if (bot is { Deleted: false, Alive: true } && !speaker.Deleted &&
                    speaker.InRange(bot.Location, TalkRange))
                {
                    bot.Say(line);
                }
            });
        }

        private static void Reply(PlayerBot bot, Mobile speaker, string category,
            ShopStock stock, int price)
        {
            var line = ChatLibrary.PickRandom(category);
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            line = Fill(line, stock, price);

            var d = bot.GetDirectionTo(speaker);
            if (bot.Direction != d)
            {
                bot.Direction = d;
            }

            // Same typing pause the rest of the responder uses — an
            // instant answer is the loudest tell there is.
            double delay = 0.9 + Utility.RandomDouble() * 1.1 +
                           Math.Min(line.Length * 0.04, 1.2);
            Timer.DelayCall(TimeSpan.FromSeconds(delay), () =>
            {
                if (bot is { Deleted: false, Alive: true, Hidden: false } && !speaker.Deleted)
                {
                    bot.Say(line);
                }
            });

            Console.WriteLine($"[shop] {bot.Name} -> {speaker.Name}: {category} ({price}gp)");
        }

        private static string Fill(string line, ShopStock stock, int price) =>
            line.Replace("{item}", stock.Noun, StringComparison.Ordinal)
                .Replace("{price}", BotShop.Coin(price), StringComparison.Ordinal);

        // -----------------------------------------------------------------
        // Parsing what people actually typed.
        // -----------------------------------------------------------------

        // A number anywhere in the sentence: "3k for the halberd", "ill go
        // 2500". Ignores digits that are part of a word.
        public static int ParseGold(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsDigit(text[i]))
                {
                    continue;
                }
                if (i > 0 && char.IsLetter(text[i - 1]))
                {
                    continue; // mid-word, e.g. "b19"
                }

                int j = i;
                while (j < text.Length && (char.IsDigit(text[j]) || text[j] == '.' ||
                                           text[j] == ','))
                {
                    j++;
                }

                // "3k" is the English shorthand for the same thing; "3천"
                // and "1만" are the Korean one. Both put the scale after the
                // digits, and both are read here so a price is a price in
                // either language.
                var span = text[i..j].Replace(",", "", StringComparison.Ordinal);
                bool k = j < text.Length && (text[j] == 'k' || text[j] == 'K');

                if (double.TryParse(span, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var value))
                {
                    if (k)
                    {
                        value *= 1000;
                    }
                    else if (BotKorean.TryMoneyScale(text, j, out int scale, out _))
                    {
                        value *= scale;
                    }

                    int gold = (int)Math.Round(value);
                    if (gold > 0 && gold < 100_000_000)
                    {
                        return gold;
                    }
                }

                i = j;
            }
            return 0;
        }

        // A message that is ONLY a number ("4k", "3500", "2.5k?"). Used
        // for the bare-offer case so ordinary chat with a digit in it
        // ("meet me at 2 pm") doesn't read as a bid. "3천" and "2만원" are
        // the same bid written the Korean way.
        private static int ParseBareGold(string text)
        {
            var t = text.Trim().TrimEnd('?', '!', '.', ' ');
            if (t.Length == 0 || t.Length > 12)
            {
                return 0;
            }

            foreach (var c in t)
            {
                if (!char.IsDigit(c) && c != 'k' && c != 'K' && c != '.' && c != ',' &&
                    c != '천' && c != '만' && c != '원')
                {
                    return 0;
                }
            }
            return ParseGold(t);
        }

        // Did they name the thing on offer? The stock noun carries its
        // adjectives ("exceptional halberd"), so match on the last word —
        // nobody types the whole thing.
        //
        // Korean names it in Korean: "할버드 5천". The alias table appends
        // the English noun the stock row is written in, which is the same
        // bridge BotAppraisal already builds for "hally" and "regs".
        private static bool MentionsGoods(string lower, ShopStock stock)
        {
            var noun = stock.Noun;
            int sp = noun.LastIndexOf(' ');
            var head = sp >= 0 ? noun[(sp + 1)..] : noun;

            if (head.Length >= 3 && lower.Contains(head, StringComparison.Ordinal))
            {
                return true;
            }

            return BotAppraisal.Mentions(BotAppraisal.ExpandSlang(lower), noun);
        }

        private static string StripName(string lower, string botName)
        {
            if (string.IsNullOrEmpty(botName))
            {
                return lower;
            }
            int sp = botName.IndexOf(' ');
            var first = (sp > 0 ? botName[..sp] : botName).ToLowerInvariant();
            return first.Length < 3
                ? lower
                : lower.Replace(first, "", StringComparison.Ordinal).Trim(' ', ',');
        }

        // Nearest bot holding stock wins the question. Ties go to whoever
        // the speech pass reaches first, which is fine — two sellers on the
        // same tile is not a case worth arbitrating.
        private static bool IsClosestSeller(PlayerBot bot, Mobile speaker, int myDist)
        {
            if (speaker.Map == null)
            {
                return true;
            }

            foreach (var m in speaker.Map.GetMobilesInRange(speaker.Location, TalkRange))
            {
                if (m == bot || m is not PlayerBot other || other.Deleted ||
                    !other.Alive || other.Hidden || other.LoggingOut ||
                    !BotShop.HasStock(other))
                {
                    continue;
                }

                int dx = Math.Abs(other.X - speaker.X);
                int dy = Math.Abs(other.Y - speaker.Y);
                if ((dx > dy ? dx : dy) < myDist)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool MatchesAny(string lower, string[] phrases)
        {
            // Punctuation directly after a phrase used to hide it from every
            // test below, because each one wants a space where the message
            // carries on. "deal!", "sold!", "ok." and "deal, drop it on me"
            // were all silently ignored, and those are the normal ways to
            // type it. Normalised HERE rather than at the call sites so no
            // future one can forget.
            //
            // Price parsing deliberately does not get this: it would read
            // "1,200" as two numbers.
            lower = BotAppraisal.Spaced(lower);

            foreach (var p in phrases)
            {
                if (lower == p || lower.StartsWith(p + " ", StringComparison.Ordinal) ||
                    lower.EndsWith(" " + p, StringComparison.Ordinal) ||
                    lower.Contains(" " + p + " ", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
