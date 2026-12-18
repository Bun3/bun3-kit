using System;
using System.Diagnostics;
using System.Text;
using NUnit.Framework;

namespace Bun3.BadWords.Tests
{
    public class DefaultDictionaryTests
    {
        [TestCase("시발")]
        [TestCase("ㅅㅂ")]
        [TestCase("병신")]
        [TestCase("fuck")]
        [TestCase("b1tch")]
        [TestCase("f u c k")]
        [TestCase("fuuuck")]
        [TestCase("개새끼")]
        [TestCase("개 새끼")]
        [TestCase("미친새끼")]
        [TestCase("장애새끼")]
        [TestCase("개세끼")]
        public void BlocksStrongWords(string text) => AssertBlocked(text);

        [TestCase("시발점")]
        [TestCase("다시 발견")]
        [TestCase("수박")]
        [TestCase("class")]
        [TestCase("assassin")]
        [TestCase("Scunthorpe")]
        [TestCase("but")]
        [TestCase("document")]
        [TestCase("accumulate")]
        [TestCase("탈출친구")]
        [TestCase("방장")]
        [TestCase("먼저 온 친구")]
        [TestCase("공룡조련사")]
        [TestCase("Player")]
        [TestCase("dinosaur")]
        [TestCase("Jurassic")]
        [TestCase("hello world")]
        [TestCase("가")]
        [TestCase("공룡 다리 발자국")]
        [TestCase("게놈")]
        [TestCase("새까만")]
        [TestCase("10광년")]
        [TestCase("TV")]
        [TestCase("새끼공룡")]
        [TestCase("Siva")]
        [TestCase("H")]
        [TestCase("Cocoon")]
        [TestCase("세끼")]
        // Owner ruling (2026-10-14): Latin text is never read as Korean keyboard input.
        [TestCase("sra")]
        [TestCase("torri")]
        [TestCase("rotor")]
        [TestCase("rosmarin")]
        [TestCase("tlqkf")]
        public void PassesOrdinaryText(string text) => AssertPasses(text);

        // Owner decision (2026-10-13): arguable words pass; compounds such as 개새끼 stay blocked.
        [TestCase("개드립")]
        [TestCase("개소리")]
        [TestCase("운지")]
        [TestCase("새끼")]
        [TestCase("빨갱이")]
        [TestCase("급식충")]
        [TestCase("김치녀")]
        [TestCase("꺼져")]
        [TestCase("또라이")]
        [TestCase("듣보잡")]
        [TestCase("domination")]
        [TestCase("collared")]
        [TestCase("collaring")]
        [TestCase("fingering")]
        [TestCase("fingered")]
        [TestCase("intercourse")]
        [TestCase("nude")]
        [TestCase("topless")]
        [TestCase("bareback")]
        [TestCase("skeet")]
        [TestCase("playboy")]
        [TestCase("bastard")]
        [TestCase("panties")]
        [TestCase("grope")]
        [TestCase("enby")]
        [TestCase("cishet")]
        public void PassesOwnerAllowedWords(string text) => AssertPasses(text);

        [TestCase("hijo de puta")]
        [TestCase("pendejo")]
        [TestCase("gilipollas")]
        [TestCase("chinga tu madre")]
        [TestCase("caralho")]
        [TestCase("filho da puta")]
        [TestCase("arrombado")]
        [TestCase("vai se foder")]
        [TestCase("salope")]
        [TestCase("connard")]
        [TestCase("enculé")]
        [TestCase("nique ta mère")]
        [TestCase("vaffanculo")]
        [TestCase("puttana")]
        [TestCase("coglione")]
        [TestCase("figlio di puttana")]
        [TestCase("Hurensohn")]
        [TestCase("Fotze")]
        [TestCase("Wichser")]
        [TestCase("fick dich")]
        [TestCase("klootzak")]
        [TestCase("kutwijf")]
        [TestCase("putang ina")]
        [TestCase("tangina")]
        [TestCase("kantot")]
        // Owner ruling (2026-10-14): plain sexual words block in every language.
        [TestCase("sexo")]
        [TestCase("sexe")]
        [TestCase("sesso")]
        [TestCase("seks")]
        [TestCase("Sex")]
        [TestCase("masturbate")]
        [TestCase("masturbación")]
        [TestCase("masturbieren")]
        [TestCase("Selbstbefriedigung")]
        [TestCase("orgasmo")]
        [TestCase("pagtatalik")]
        [TestCase("Onanie")]
        [TestCase("onanismo")]
        [TestCase("zelfbevrediging")]
        // Word boundaries and allows added in the final review keep these blocked.
        [TestCase("tang ina mo")]
        [TestCase("gang bang")]
        [TestCase("bang bus")]
        [TestCase("dio cane")]
        [TestCase("big cocks")]
        [TestCase("tomar no cu")]
        [TestCase("cuntass")]
        [TestCase("MrHands")]
        public void BlocksStrongWordsInLatinScriptLanguages(string text) => AssertBlocked(text);

        // Nicknames glue words, so word-boundary roots miss joined phrases.
        [TestCase("HijoDePuta")]
        [TestCase("Hijueputa")]
        [TestCase("ChingaTuMadre")]
        [TestCase("ConchaDeTuMadre")]
        [TestCase("FilhoDaPuta")]
        [TestCase("TomarNoCu")]
        [TestCase("FilsDePute")]
        [TestCase("NiqueTaMere")]
        [TestCase("NiqueTaRace")]
        [TestCase("FigliodiPuttana")]
        [TestCase("FiglioDiTroia")]
        [TestCase("FickDich")]
        public void BlocksJoinedFormsOfLatinScriptPhrases(string text) => AssertBlocked(text);

        [TestCase("con")]
        [TestCase("del")]
        [TestCase("mama")]
        [TestCase("año")]
        [TestCase("negro")]
        [TestCase("comer")]
        [TestCase("bitte")]
        [TestCase("nicht")]
        [TestCase("Straße")]
        [TestCase("computadora")]
        [TestCase("disputa")]
        [TestCase("economía")]
        [TestCase("economy")]
        [TestCase("computation")]
        [TestCase("computer")]
        [TestCase("député")]
        [TestCase("réputation")]
        [TestCase("cuidado")]
        [TestCase("fica")]
        [TestCase("anno")]
        [TestCase("ano")]
        [TestCase("bobo")]
        [TestCase("tanga")]
        [TestCase("salamat")]
        [TestCase("bedankt")]
        [TestCase("lekker")]
        [TestCase("certificate")]
        [TestCase("difficulty")]
        [TestCase("brochure")]
        [TestCase("Monaco")]
        [TestCase("Moses")]
        [TestCase("alcohol")]
        [TestCase("connect")]
        [TestCase("sexual")]
        [TestCase("sexy")]
        [TestCase("ambos sexos")]
        [TestCase("sexuel")]
        [TestCase("sessuale")]
        [TestCase("possesso")]
        [TestCase("assessore")]
        [TestCase("seksueel")]
        [TestCase("sekse")]
        [TestCase("seeks")]
        [TestCase("Sussex")]
        [TestCase("matalik")]
        [TestCase("pagtalikod")]
        [TestCase("matatalik")]
        [TestCase("matatalik na kaibigan")]
        [TestCase("pinakamatatalik")]
        // An ordinary word joined onto a multi-word entry (Tagalog linker -ng, a word ending or starting with an entry word).
        [TestCase("batang ina")]
        [TestCase("ibang bus")]
        [TestCase("sumakay ka sa ibang bus")]
        [TestCase("hanggang bangko")]
        [TestCase("Claudio Canela")]
        [TestCase("giant cockroach")]
        [TestCase("knowledge plays a role")]
        [TestCase("meatball gravy")]
        [TestCase("strap onto")]
        [TestCase("Monique ta mère")]
        [TestCase("tomar no cuidado")]
        [TestCase("sweet dreams")]
        [TestCase("Mr Handsome")]
        [TestCase("MrHandsome")]
        [TestCase("cannon fodder")]
        [TestCase("CannonFodder")]
        [TestCase("putahe")]
        [TestCase("putakti")]
        [TestCase("putative")]
        [TestCase("buonanima")]
        [TestCase("cuntas")]
        [TestCase("cuntasóir")]
        public void PassesEverydayWordsInLatinScriptLanguages(string text) => AssertPasses(text);

        [TestCase("хуй")]
        [TestCase("x\u0443\u0439")]
        [TestCase("х у й")]
        [TestCase("пизда")]
        [TestCase("блядь")]
        [TestCase("иди нахуй")]
        [TestCase("pizda")]
        [TestCase("ちんこ")]
        [TestCase("チンコ")]
        [TestCase("\uFF81\uFF9D\uFF7A")]
        [TestCase("ち ん こ")]
        [TestCase("まんこ")]
        [TestCase("操你妈")]
        [TestCase("操你媽")]
        [TestCase("傻逼")]
        [TestCase("他媽的")]
        [TestCase("ебут")]
        [TestCase("заебал")]
        [TestCase("ёбарь")]
        [TestCase("шлюшка")]
        [TestCase("гондон")]
        [TestCase("мандавошка")]
        // Owner ruling (2026-10-14): plain sexual words block in every language.
        [TestCase("секс")]
        [TestCase("заниматься сексом")]
        [TestCase("мастурбация")]
        [TestCase("онанизм")]
        [TestCase("оргазм")]
        [TestCase("セックス")]
        [TestCase("せっくす")]
        [TestCase("オナニー")]
        [TestCase("オーガズム")]
        [TestCase("做爱")]
        [TestCase("做愛")]
        [TestCase("性交")]
        [TestCase("自慰")]
        [TestCase("手淫")]
        // Junction allows cover only the ordinary compound, so these sexual sentences still block.
        [TestCase("做爱心情")]
        [TestCase("做爱国产视频")]
        [TestCase("做爱好爽")]
        [TestCase("这叫做爱")]
        [TestCase("性交流群")]
        [TestCase("性交换")]
        [TestCase("第一次性交")]
        [TestCase("日你妈的")]
        [TestCase("日你妈逼")]
        [TestCase("周日你妈死了")]
        [TestCase("ウルトラマンコ")]
        [TestCase("バカフェラ")]
        [TestCase("キスかフェラ")]
        public void BlocksStrongWordsInOtherScripts(string text) => AssertBlocked(text);

        [TestCase("тебе")]
        [TestCase("хлеб")]
        [TestCase("рубля")]
        [TestCase("где батарея")]
        [TestCase("застрахуйте")]
        [TestCase("употреблять")]
        [TestCase("оскорблять")]
        [TestCase("колебание")]
        [TestCase("сукно")]
        [TestCase("привет")]
        [TestCase("男性")]
        [TestCase("奶茶")]
        [TestCase("操作")]
        [TestCase("体操")]
        [TestCase("妈妈")]
        [TestCase("媽媽")]
        [TestCase("鸡肉")]
        [TestCase("日本")]
        [TestCase("フェラーリ")]
        [TestCase("カフェラテ")]
        [TestCase("ちんちん電車")]
        [TestCase("ガチンコ")]
        [TestCase("こんにちは")]
        [TestCase("плохую")]
        [TestCase("команда")]
        [TestCase("дебаты")]
        [TestCase("хребет")]
        [TestCase("погребальный")]
        [TestCase("щебетать")]
        [TestCase("небанальный")]
        [TestCase("скипидар")]
        [TestCase("escupidor")]
        [TestCase("lapidar")]
        [TestCase("おめこぼし")]
        [TestCase("ガイジン")]
        [TestCase("まちがいじゃない")]
        [TestCase("あけおめことよろ")]
        [TestCase("たなかくんにきいて")]
        [TestCase("キッチンコーナー")]
        [TestCase("сексуальный")]
        [TestCase("секси")]
        [TestCase("Эссекс")]
        [TestCase("квартиронаниматель")]
        [TestCase("性別")]
        [TestCase("性别")]
        [TestCase("ユニセックス")]
        [TestCase("理性交流")]
        [TestCase("女性交流群")]
        [TestCase("和女性交谈")]
        [TestCase("和女性交往")]
        [TestCase("不純異性交遊")]
        [TestCase("亲自慰问")]
        [TestCase("这就叫做爱情")]
        [TestCase("做爱心公益")]
        [TestCase("做爱国者")]
        [TestCase("他把读书当做爱好")]
        [TestCase("给你做爱吃的菜")]
        [TestCase("異性交際")]
        [TestCase("一次性交易")]
        [TestCase("一次性交清")]
        [TestCase("一次性交付")]
        [TestCase("一次性交通卡")]
        [TestCase("国际性交流")]
        [TestCase("个性交友")]
        [TestCase("慢性交感神经")]
        [TestCase("周日你妈妈来吗")]
        [TestCase("星期日你妈妈在家吗")]
        [TestCase("生日你妈妈送了什么")]
        [TestCase("今日你媽媽好嗎")]
        [TestCase("ヒューマンコメディ")]
        [TestCase("アイアンマンコスプレ")]
        [TestCase("ウルトラマンコレクション")]
        [TestCase("カフェライブ")]
        public void PassesEverydayWordsInOtherScripts(string text) => AssertPasses(text);

        // Owner ruling (2026-10-14): mild words pass in every language.
        [TestCase("mierda")]
        [TestCase("merda")]
        [TestCase("merde")]
        [TestCase("Scheiße")]
        [TestCase("scheisse")]
        [TestCase("kacke")]
        [TestCase("culo")]
        [TestCase("bastardo")]
        [TestCase("idiota")]
        [TestCase("クソ")]
        [TestCase("バカ")]
        [TestCase("アホ")]
        [TestCase("笨蛋")]
        [TestCase("白痴")]
        [TestCase("shithead")]
        [TestCase("pissing")]
        public void PassesMildWords(string text) => AssertPasses(text);

        [Test]
        public void MaskAgreesWithContainsBadWordOnEveryDefaultEntry()
        {
            foreach (string entry in BadWordFilter.DefaultEntries)
            {
                string body = entry.TrimStart('!').Trim('|');
                bool masked = BadWordFilter.Default.Mask(body) != body;
                Assert.That(masked, Is.EqualTo(BadWordFilter.Default.ContainsBadWord(body)), entry);
            }
        }

        static void AssertBlocked(string text)
        {
            Assert.That(BadWordFilter.Default.ContainsBadWord(text), Is.True, text);
            Assert.That(BadWordFilter.Default.Mask(text), Does.Contain("*"), text);
        }

        static void AssertPasses(string text)
        {
            Assert.That(BadWordFilter.Default.ContainsBadWord(text), Is.False, BadWordFilter.Default.Explain(text));
            Assert.That(BadWordFilter.Default.Mask(text), Is.SameAs(text));
        }

        [Test]
        public void ReportsDefaultBuildCost()
        {
            long before = GC.GetTotalMemory(true);
            var watch = Stopwatch.StartNew();
            var filter = new BadWordFilter(BadWordFilter.DefaultEntries);
            watch.Stop();
            long retained = GC.GetTotalMemory(true) - before;
            GC.KeepAlive(filter);
            Assert.Pass(
                "entries="
                    + BadWordFilter.DefaultEntries.Count
                    + " buildMs="
                    + watch.Elapsed.TotalMilliseconds.ToString("F1")
                    + " retainedBytes="
                    + retained
            );
        }

        [Test]
        public void ReportsScanCost()
        {
            const int iterations = 100000;
            string[] inputs =
            {
                "Player One",
                "탈출친구",
                "f.u.c.k you",
                "привет как дела",
                "こんにちは今日はいい天気",
                "你好世界朋友们",
            };
            var report = new StringBuilder();
            foreach (string input in inputs)
            {
                for (int i = 0; i < 1000; i++)
                {
                    BadWordFilter.Default.ContainsBadWord(input);
                }

                var watch = Stopwatch.StartNew();
                for (int i = 0; i < iterations; i++)
                {
                    BadWordFilter.Default.ContainsBadWord(input);
                }

                watch.Stop();
                report
                    .Append(input)
                    .Append('=')
                    .Append((watch.Elapsed.TotalMilliseconds * 1000000 / iterations).ToString("F0"))
                    .Append("ns ");
            }

            Assert.Pass(report.ToString());
        }
    }
}
