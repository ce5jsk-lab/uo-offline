// =========================================================================
// BotKorean.cs — reading Korean the way Korean is actually typed.
//
// Every matcher in the bots was written for English, and English marks its
// words with spaces: "party?", "how much", "i have one". Korean does not.
// A party invite is "파티하자", a price question is "얼마예요?", an answer is
// "할버드 있어요" — the noun, the particle and the verb are one unbroken
// string, and a matcher that wants a space on both sides of its phrase
// sees none of them.
//
// So the same three rules run everywhere Korean is read:
//
//   1. MATCH INSIDE THE WORD, NOT AT ITS EDGE.  Keywords are matched
//      against a packed form of the line (Pack): lowercase, punctuation
//      and spaces dropped, so "파티, 하자!" and "파티하자" are the same
//      eight syllables. Two-syllable stems, so "팔" does not light up
//      every line containing "팔라딘".
//
//   2. SHORT ANSWERS ONLY COUNT ALONE.  "응", "네", "콜" mean yes as a
//      whole line; as a fragment of one ("응급처치 배우러 가자") they do
//      not. SaysOnly is for those, Says for everything else.
//
//   3. A KOREAN SENTENCE IS SHORTER THAN AN ENGLISH ONE.  "여기서 뭐해?"
//      is seven characters and a complete question; a threshold tuned for
//      English ("more than 24 characters") would keep every Korean line
//      away from the model. BeyondGreeting counts syllables instead.
//
// The item names a player types are Korean too, and the shop tables are in
// English ("halberd", "bandages"). ItemAliases bridges that: a Korean name
// in the line appends the English noun the stock table knows, which is the
// same trick BotAppraisal already plays for "hally" and "regs".
// =========================================================================

using System;
using System.Text;

namespace Server.CustomBots
{
    public static class BotKorean
    {
        // -----------------------------------------------------------------
        // Hangul ranges: precomposed syllables (가~힣), the compatibility
        // jamo people type as laughter and shorthand (ㄱㄱ, ㅇㅋ), and the
        // conjoining jamo a decomposed input method can produce.
        // -----------------------------------------------------------------
        private static bool IsHangul(char c) =>
            c is >= '\uAC00' and <= '\uD7A3' ||
            c is >= '\u3131' and <= '\u318E' ||
            c is >= '\u1100' and <= '\u11FF';

        public static bool HasHangul(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            foreach (var c in text)
            {
                if (IsHangul(c))
                {
                    return true;
                }
            }
            return false;
        }

        // -----------------------------------------------------------------
        // Pack — the form Korean keywords are matched in.
        //
        // Spaces, commas, question marks and the rest of it disappear, and
        // what is left is one continuous string of letters and digits.
        // "얼마예요?" and "얼마 예요" both become "얼마예요", which is what
        // a keyword list can be written against.
        //
        // One utterance is read by every bot that hears it, and each of them
        // asks several keyword lists, so the packing is remembered for the
        // last line seen. The world runs on one thread, the same string
        // instance is handed to every listener, and the cache is keyed on
        // the instance — a miss costs exactly what it always did.
        // -----------------------------------------------------------------
        [ThreadStatic] private static string _packedFrom;
        [ThreadStatic] private static string _packed;

        public static string Pack(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            if (ReferenceEquals(text, _packedFrom))
            {
                return _packed;
            }

            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                var ch = char.ToLowerInvariant(c);

                if (char.IsLetterOrDigit(ch) || IsHangul(ch))
                {
                    sb.Append(ch);
                }
            }

            _packedFrom = text;
            _packed = sb.ToString();
            return _packed;
        }

        // Does the line contain any of these stems, anywhere inside a word?
        // The call sites pass Korean stems of two syllables or more, which
        // is what keeps this from reading Korean text as a game command.
        public static bool Says(string lower, params string[] stems)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return false;
            }

            foreach (var stem in stems)
            {
                if (!string.IsNullOrEmpty(stem) &&
                    packed.Contains(stem, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // A one-syllable answer is only an answer when it IS the line.
        // "응" is yes; "응급처치" is not.
        public static bool SaysOnly(string lower, params string[] words)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return false;
            }

            foreach (var word in words)
            {
                if (!string.IsNullOrEmpty(word) && packed == word)
                {
                    return true;
                }
            }
            return false;
        }

        // -----------------------------------------------------------------
        // Greetings. A hello starts the line in Korean as it does in
        // English ("안녕", "안녕하세요", "하이", "반가워요", "ㅎㅇ").
        // -----------------------------------------------------------------
        private static readonly string[] GreetingStems =
        {
            "안녕", "안뇽", "하이", "하잉", "반가", "반갑", "여보세요", "헬로", "ㅎㅇ",
            "좋은아침", "굿모닝", "수고했", "수고하셨",
        };

        public static bool IsGreeting(string lower)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return false;
            }

            foreach (var g in GreetingStems)
            {
                if (packed.StartsWith(g, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // Has anything but the hello been said? "안녕하세요" is a greeting and
        // gets a greeting back; "안녕하세요 대장장이 어디예요" is a sentence and
        // belongs to the model.
        //
        // Korean has a handful of complete ways to say hello and each of
        // them is short, so the test is exact rather than a length: a
        // stem plus one of the polite tails people finish it with, and
        // nothing else in the line. Anything more is a message. When this
        // is wrong in the direction of "sentence", the model answers a
        // hello the way a person would; when it is wrong the other way, a
        // real question gets a canned "hi", which reads as a bot that was
        // not listening.
        private static readonly string[] GreetingTails =
        {
            "", "요", "여", "염", "용", "임", "다", "들", "여러분",
            "워", "워요", "워여", "와요",
            "합니다", "합니다요", "했습니다",
            "습니다", "십니까", "습니까",
            "하세요", "하십니까", "하세여", "하시죠", "하시나요", "세요",
            "이에요", "에요", "입니다", "인가요",
        };

        public static bool BeyondGreeting(string lower)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return false;
            }

            foreach (var g in GreetingStems)
            {
                foreach (var t in GreetingTails)
                {
                    if (packed == g + t)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        // -----------------------------------------------------------------
        // Questions. Korean often arrives without the question mark the
        // English branch leans on, so the interrogatives carry it.
        // -----------------------------------------------------------------
        private static readonly string[] QuestionWords =
        {
            "뭐", "뭔", "뭐가", "무슨", "무엇", "어디", "어딨", "누구", "언제",
            "왜", "어떻", "어떤", "얼마", "몇", "어때", "알려줘", "알려주",
            "가르쳐", "궁금", "어케", "혹시", "갈래", "줄래", "할래", "볼래",
            "된다", "되나", "있나", "있냐", "맞아", "맞나",
        };

        // Endings that make a line a question even with no interrogative in
        // it: "갈 수 있습니까", "어디야?", "괜찮지".
        private static readonly string[] QuestionEndings =
        {
            "까", "니", "냐", "죠", "나요", "가요", "인가", "세요", "래요",
            "을까", "ㄹ까", "음?", "임?",
        };

        public static bool Asks(string lower)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return false;
            }

            foreach (var w in QuestionWords)
            {
                if (packed.Contains(w, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            // "그래"(yes) and "그럼"(then) are answers, not questions, and
            // both end in 래/럼 shapes the endings would otherwise catch.
            if (packed is "그래" or "그래요" or "그럼" or "그러니까")
            {
                return false;
            }

            foreach (var e in QuestionEndings)
            {
                if (packed.EndsWith(e, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // -----------------------------------------------------------------
        // A name called in Korean. "tobias야 뭐해", "울릭아 안녕" — the
        // particle is welded straight onto the name, so the Latin
        // whole-word test the responder uses sees a letter where it wants a
        // space and refuses the one line that was definitely addressed to
        // that bot. Hangul is a different script and can never be part of a
        // Latin name, so here it counts as the boundary a space would be.
        // -----------------------------------------------------------------
        public static bool ContainsName(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word) ||
                word.Length < 2)
            {
                return false;
            }

            int i = 0;
            while ((i = text.IndexOf(word, i, StringComparison.Ordinal)) >= 0)
            {
                bool startOk = i == 0 || !IsNameChar(text[i - 1]);
                int end = i + word.Length;
                bool endOk = end >= text.Length || !IsNameChar(text[end]);

                if (startOk && endOk)
                {
                    return true;
                }

                i = end;
            }
            return false;
        }

        private static bool IsNameChar(char c) => char.IsLetter(c) && !IsHangul(c);

        // -----------------------------------------------------------------
        // Korean prices. "3천" and "1만" are how the numbers are typed when
        // nobody wants to count zeros; the scale comes AFTER the digits,
        // where the English "5k" also puts it.
        //
        // The scale only counts when nothing word-like follows it: "5천원"
        // and "5천에" are money, "5만드레이크" is five mandrakes.
        // -----------------------------------------------------------------
        public static bool TryMoneyScale(string text, int at, out int multiplier, out int width)
        {
            multiplier = 1;
            width = 0;

            if (string.IsNullOrEmpty(text) || at < 0 || at >= text.Length)
            {
                return false;
            }

            int scale;
            switch (text[at])
            {
                case '천': scale = 1_000; break;
                case '만': scale = 10_000; break;
                default: return false;
            }

            int next = at + 1;
            if (next < text.Length)
            {
                char c = text[next];
                bool endsIt = !char.IsLetterOrDigit(c) || c is '원' or '짜' or '에' or '임'
                    or '이' or '요' or '쯤';
                if (!endsIt)
                {
                    return false;
                }
            }

            multiplier = scale;
            width = 1;
            return true;
        }

        // -----------------------------------------------------------------
        // Korean item names → the English nouns the stock table knows.
        //
        // The client is Korean, so a player shouts "할버드 팝니다" and the
        // shop tables have never heard of it. Each name below appends the
        // noun BotAppraisal would otherwise only find in English, which
        // makes the price band and the buyer's appetite resolve exactly as
        // they do for "wts halberd".
        //
        // Names differ between clients and eras, so a name that is missing
        // here is missing from the trade matchers too — add the row and it
        // works, no other change needed.
        // -----------------------------------------------------------------
        private static readonly (string Name, string Noun)[] Items =
        {
            // reagents
            ("흑진주", "black pearl"),
            ("블러드모스", "blood moss"),
            ("피의이끼", "blood moss"),
            ("마늘", "garlic"),
            ("인삼", "ginseng"),
            ("만드레이크", "mandrake"),
            ("나이트쉐이드", "nightshade"),
            ("밤그늘", "nightshade"),
            ("거미줄", "spider silk"),
            ("유황재", "sulfurous ash"),

            // bulk
            ("붕대", "bandages"),
            ("철괴", "iron ingots"),
            ("철주괴", "iron ingots"),
            ("가죽", "leather"),
            ("생가죽", "hides"),
            ("나무판자", "boards"),
            ("판자", "boards"),
            ("화살", "arrows"),
            ("석궁화살", "bolts"),

            // weapons
            ("할버드", "halberd"),
            ("바디시", "bardiche"),
            ("카타나", "katana"),
            ("가타나", "katana"),
            ("크리스", "kryss"),
            ("브로드소드", "broadsword"),
            ("롱소드", "longsword"),
            ("워해머", "war hammer"),
            ("메이스", "mace"),
            ("마울", "maul"),
            ("워포크", "war fork"),
            ("스피어", "spear"),
            ("시미터", "scimitar"),
            ("크로스보우", "crossbow"),
            ("석궁", "crossbow"),
            ("헤비크로스보우", "heavy xbow"),
            ("활", "bow"),

            // armour
            ("플레이트", "plate tunic"),
            ("판금갑옷", "plate tunic"),
            ("체인", "chain tunic"),
            ("스터드", "studded tunic"),
            ("링메일", "ringmail tunic"),
            ("히터실드", "heater shield"),
            ("히터방패", "heater shield"),
            ("카이트실드", "kite shield"),
            ("카이트방패", "kite shield"),

            // scrolls and clothes
            ("리콜스크롤", "recall scrolls"),
            ("귀환스크롤", "recall scrolls"),
            ("게이트스크롤", "gate scrolls"),
            ("마크스크롤", "mark scrolls"),
            ("그힐스크롤", "gheal scrolls"),
            ("이볼트스크롤", "ebolt scrolls"),
            ("망토", "cloak"),
            ("로브", "robe"),
            ("킬트", "kilt"),
            ("더블릿", "doublet"),
        };

        // The nouns a Korean line names, ready to be appended to it: " " +
        // "halberd", or "" when nothing matched. Same shape BotAppraisal's
        // own slang table uses.
        public static string ItemAliases(string lower)
        {
            var packed = Pack(lower);
            if (packed.Length == 0)
            {
                return "";
            }

            var found = new StringBuilder();
            foreach (var (name, noun) in Items)
            {
                if (packed.Contains(name, StringComparison.Ordinal))
                {
                    found.Append(' ').Append(noun);
                }
            }

            return found.ToString();
        }
    }
}
