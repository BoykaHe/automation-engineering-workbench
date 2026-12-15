using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcp.Logic;
using TiaMcp.Logic.Documentation;
using TiaMcp.Logic.Generation;
using Xunit;

namespace TiaMcp.Generation.Tests
{
    // Offline help and manuals index (FEAT-PROD-d1). Every fixture is generated here: synthetic topic zips in the V20/V21 layout
    // (<installRoot>\Help\<culture>\*.zip with <package>/<page>.htm XHTML and a backslash "Toc\Default.xml") filled with invented text.
    public sealed class OfflineDocumentationTests : IDisposable
    {
        private readonly string root = Path.Combine(AppContext.BaseDirectory, "offline-docs", Guid.NewGuid().ToString("N"));
        private string Install => Path.Combine(root, "Portal V21");
        private string Data => Path.Combine(root, "data");
        private string Culture(string culture) => Path.Combine(Install, "Help", culture);

        public OfflineDocumentationTests() => Directory.CreateDirectory(root);
        private readonly List<string> links = new List<string>();

        public void Dispose()
        {
            foreach (string link in links) if (Directory.Exists(link)) Directory.Delete(link);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private OfflineDocumentation Docs(OfflineDocumentationLimits? limits = null, string? install = null) =>
            new OfflineDocumentation(install ?? Install, "21", Data, limits);

        // Three zips: a Toc-only root package, the controller package (nested Toc whose root points into the first zip), and filler.
        private void WriteEnglishHelp()
        {
            Directory.CreateDirectory(Culture("en-US"));
            WriteZip(Culture("en-US"), "SynthRootenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] = Toc(("synthetic-node-root-000000000000000000000000001", "Synthetic engineering root", "outside-root")) });
            WriteZip(Culture("en-US"), "SynthCtrlenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] = Toc(
                    ("synthetic-node-pkg-0000000000000000000000000002", "Synthetic controllers", "synthetic-node-root-000000000000000000000000001"),
                    ("synthetic-node-page-000000000000000000000000003", "Invented PID_Compact block", "synthetic-node-pkg-0000000000000000000000000002"),
                    ("synthetic-node-page-000000000000000000000000004", "Invented Modbus client", "synthetic-node-pkg-0000000000000000000000000002")),
                ["900000000001/900000000001.htm"] =
                    Page("synthetic-node-pkg-0000000000000000000000000002", "Synthetic controllers", "Overview of invented controller pages."),
                ["900000000001/900000000002.htm"] = Page("synthetic-node-page-000000000000000000000000003", "Invented PID_Compact block",
                    "The invented PID_Compact sample sets ErrorBits and reports STATUS 16#80C4 when the made-up parameter Setpoint_Limit is exceeded."),
                ["900000000001/900000000003.htm"] = Page("synthetic-node-page-000000000000000000000000004", "Invented Modbus client",
                    "The invented MB_CLIENT example lists the made-up parameter REQ and the made-up status W#16#7001."),
                ["images/missing_image_50x50.png"] = new byte[] { 1, 2, 3 } });
            WriteZip(Culture("en-US"), "SynthMiscenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] =
                    Toc(("synthetic-node-misc-000000000000000000000000005", "Invented miscellany", "synthetic-node-root-000000000000000000000000001")),
                ["900000000010/900000000010.htm"] =
                    Page("synthetic-node-misc-000000000000000000000000005", "Invented miscellany", "Filler text about invented lamps.") });
        }

        [Fact]
        public void Chapter_path_comes_from_the_nested_toc_across_zips()
        {
            WriteEnglishHelp();
            var result = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(result.Help!.HelpAvailable);
            Assert.True(result.Help.IndexComplete);
            var hit = result.Hits[0];
            Assert.Equal("tiaHelp", hit.Source);
            Assert.Equal("Invented PID_Compact block", hit.Title);
            Assert.Equal(new[] { "Synthetic engineering root", "Synthetic controllers" }, hit.ChapterPath);
            Assert.Equal("SynthCtrlenUS.zip", hit.File);
            Assert.Equal("900000000002", hit.PageId);
            Assert.Contains("PID_Compact", hit.Excerpt);
            Assert.DoesNotContain("&nbsp;", hit.Excerpt);
            var json = result.ToJson();
            Assert.True((bool)json["helpAvailable"]!);
            Assert.True((bool)json["indexComplete"]!);
            Assert.Equal("manuals", (string)json["notRun"]![0]!);
        }

        [Fact]
        public void A_cancelled_build_stops_between_zips_and_keeps_the_zips_indexed_so_far()
        {
            WriteEnglishHelp();
            using var cancel = new CancellationTokenSource();
            var limits = new OfflineDocumentationLimits { AfterZipRead = () => cancel.Cancel() };
            Assert.Throws<OperationCanceledException>(() => Docs(limits).Search("PID_Compact", "tiaHelp", cancellation: cancel.Token));
            var resumed = Docs().Help("en-US").Build();
            Assert.Equal(2, resumed.ZipsRead);
            Assert.Equal(3, resumed.ZipsIndexed);
            Assert.True(resumed.IndexComplete);
        }

        [Theory]
        [InlineData("16#80C4")]
        [InlineData("W#16#80C4")]
        [InlineData("80c4")]
        public void Status_codes_match_in_every_spelling(string query)
        {
            WriteEnglishHelp();
            var hits = Docs().Search(query, "tiaHelp").Hits;
            Assert.Equal("900000000002", Assert.Single(hits).PageId);
            Assert.Contains("16#80C4", hits[0].Excerpt);
        }

        [Fact]
        public void Tokenizer_keeps_instruction_names_parameters_and_codes()
        {
            Assert.Equal(new[] { "pid_compact", "mb_client", "setpoint_limit", "16#80C4", "16#80C4", "16#80C4", "16#80C4", "16#7001" },
                HelpTokenizer.Tokenize("PID_Compact MB_CLIENT Setpoint_Limit 16#80C4 W#16#80c4 DW#16#000080C4 80C4 0x7001"));
            Assert.Equal(new[] { "比", "比例", "例", "例积", "积", "积分", "分" }, HelpTokenizer.Tokenize("比例积分"));
        }

        [Theory]
        [InlineData("1500", "1500")]
        [InlineData("2024", "2024")]
        [InlineData("ABCD", "abcd")]
        [InlineData("DB12", "db12")]
        [InlineData("FC10", "fc10")]
        [InlineData("C100", "c100")]
        [InlineData("SFB4", "sfb4")]
        [InlineData("80C4", "16#80C4")]
        [InlineData("0080C4", "0080c4")]
        [InlineData("16#0001", "16#0001")]
        [InlineData("16#1", "16#0001")]
        [InlineData("DW#16#000080C4", "16#80C4")]
        [InlineData("16#000123456", "16#123456")]
        public void Bare_codes_are_four_hex_digits_with_a_letter_and_not_block_names(string text, string token)
            => Assert.Equal(new[] { token }, HelpTokenizer.Tokenize(text));

        [Fact]
        public void Status_codes_next_to_cjk_text_are_one_code_token()
        {
            var plain = HelpTokenizer.Tokenize("错误代码16#8090表示");
            Assert.Contains("16#8090", plain);
            Assert.DoesNotContain("16", plain);
            Assert.DoesNotContain("8090", plain);
            Assert.Contains("错", plain);
            Assert.Contains("错误", plain);
            Assert.Contains("表示", plain);
            Assert.Contains("16#8090", HelpTokenizer.Tokenize("值为W#16#8090。"));
            Assert.Contains("16#7002", HelpTokenizer.Tokenize("返回0x7002时"));
            Assert.Contains("16#8001", HelpTokenizer.Tokenize("DW#16#00008001，"));
        }

        [Theory]
        [InlineData("x16#8090")]
        [InlineData("16#8090y")]
        public void Status_codes_with_latin_neighbours_are_not_code_tokens(string text)
            => Assert.DoesNotContain("16#8090", HelpTokenizer.Tokenize(text));

        [Fact]
        public void A_status_code_between_chinese_characters_is_found()
        {
            Directory.CreateDirectory(Culture("zh-CN"));
            WriteZip(Culture("zh-CN"), "SynthCodezhCN.zip", new Dictionary<string, byte[]> {
                ["900000000001/900000000002.htm"] = Page("none", "虚构的状态页", "虚构的错误代码16#8090表示参数超限。") });
            var hit = Assert.Single(Docs().Search("16#8090", "tiaHelp", "zh-CN").Hits);
            Assert.Equal("900000000002", hit.PageId);
            Assert.Contains("16#8090", hit.Excerpt);
        }

        [Fact]
        public void An_index_written_with_an_older_format_is_rebuilt()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            string manifest = Path.Combine(index.CacheDirectory, OfflineHelpIndex.ManifestName);
            string text = File.ReadAllText(manifest);
            string current = "\"format\": " + OfflineHelpIndex.FormatVersion;
            if (!text.Contains(current)) current = "\"format\":" + OfflineHelpIndex.FormatVersion;
            Assert.Contains(current, text);
            File.WriteAllText(manifest, text.Replace(current, current.Replace(OfflineHelpIndex.FormatVersion.ToString(), "3")));
            var rebuilt = index.Build();
            Assert.Contains(rebuilt.Warnings, w => w.Contains("format or location changed"));
            Assert.Equal(3, rebuilt.ZipsRead);
            Assert.True(rebuilt.IndexComplete);
        }

        [Fact]
        public void One_character_chinese_query_matches()
        {
            Directory.CreateDirectory(Culture("zh-CN"));
            WriteZip(Culture("zh-CN"), "SynthOnezhCN.zip", new Dictionary<string, byte[]> {
                ["900000000001/900000000002.htm"] = Page("none", "虚构的阀门", "这是一个虚构的阀门页面。") });
            Assert.Equal("900000000002", Assert.Single(Docs().Search("阀", "tiaHelp", "zh-CN").Hits).PageId);
        }

        [Fact]
        public void Chinese_help_is_found_by_bigrams()
        {
            Directory.CreateDirectory(Culture("zh-CN"));
            WriteZip(Culture("zh-CN"), "SynthCtrlzhCN.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] = Toc(("synthetic-node-page-000000000000000000000000003", "虚构的控制器", "outside")),
                ["900000000001/900000000002.htm"] = Page("synthetic-node-page-000000000000000000000000003", "虚构的控制器", "这是一个虚构的比例积分控制器示例页面。") });
            var result = Docs().Search("积分控制器", "tiaHelp", "zh-CN");
            Assert.Equal("zh-CN", result.Help!.Culture);
            var hit = Assert.Single(result.Hits);
            Assert.Equal("虚构的控制器", hit.Title);
            Assert.Contains("比例积分控制器", hit.Excerpt);
        }

        [Fact]
        public void Oversized_entries_and_zip_bombs_are_skipped_and_reported()
        {
            Directory.CreateDirectory(Culture("en-US"));
            var noise = new byte[96 * 1024];
            System.Security.Cryptography.RandomNumberGenerator.Fill(noise);
            WriteZip(Culture("en-US"), "SynthCapsenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] = Toc(("synthetic-node-page-000000000000000000000000020", "Invented valve page", "outside")),
                ["900000000020/900000000020.htm"] =
                    Page("synthetic-node-page-000000000000000000000000020", "Invented valve page", "Invented valve VLV_Main text."),
                ["900000000020/900000000021.htm"] = noise,
                ["900000000020/900000000022.htm"] = Encoding.UTF8.GetBytes(new string('a', 2 * 1024 * 1024)) });
            var limits = new OfflineDocumentationLimits { MaximumEntryBytes = 64 * 1024 };
            var result = Docs(limits).Search("VLV_Main", "tiaHelp");
            Assert.Equal("900000000020", Assert.Single(result.Hits).PageId);
            Assert.Equal(1, result.Help!.Pages);
            Assert.Contains(result.Warnings, w => w.Contains("900000000021.htm") && w.Contains("larger than 65536 bytes"));
            limits.MaximumEntryBytes = 4L * 1024 * 1024;
            File.Delete(Path.Combine(Docs(limits).Help("en-US").CacheDirectory, OfflineHelpIndex.ManifestName));
            result = Docs(limits).Search("VLV_Main", "tiaHelp");
            Assert.Contains(result.Warnings, w => w.Contains("900000000022.htm") && w.Contains("compression ratio above 100"));
            Assert.Equal(2, result.Help!.Pages);
        }

        [Fact]
        public void Second_build_reads_no_zip_and_a_changed_zip_is_read_again()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            var first = index.Build();
            Assert.Equal(3, first.ZipsRead);
            Assert.True(first.IndexComplete);
            var second = index.Build();
            Assert.Equal(0, second.ZipsRead);
            Assert.True(second.IndexComplete);
            Assert.Equal(first.Pages, second.Pages);
            WriteZip(Culture("en-US"), "SynthMiscenUS.zip", new Dictionary<string, byte[]> {
                ["900000000010/900000000010.htm"] = Page("none", "Invented lamps", "Changed invented text about LAMP_Test.") });
            var third = index.Build();
            Assert.Equal(1, third.ZipsRead);
            Assert.Equal("Invented lamps", Assert.Single(Docs().Search("LAMP_Test", "tiaHelp").Hits).Title);
        }

        [Fact]
        public void Partial_build_reports_incomplete_and_resumes()
        {
            WriteEnglishHelp();
            // One fake second per page, 3.5 s per call: call 1 indexes the controller zip (3 pages) and the lamp zip (1 page), call 2 the rest.
            var time = new FakeTime();
            var limits = time.Limits(3.5);
            var first = Docs(limits).Search("lamps", "tiaHelp");
            Assert.False(first.Help!.IndexComplete);
            Assert.Equal(2, first.Help.ZipsRead);
            Assert.Equal(2, first.Help.ZipsIndexed);
            Assert.False((bool)first.ToJson()["indexComplete"]!);
            Assert.Equal("Invented miscellany", Assert.Single(first.Hits).Title);
            var second = Docs(limits).Search("lamps", "tiaHelp");
            Assert.True(second.Help!.IndexComplete);
            Assert.Equal(1, second.Help.ZipsRead);
            Assert.Equal(3, second.Help.ZipsIndexed);
            Assert.Equal(new[] { "Synthetic engineering root" }, Assert.Single(second.Hits).ChapterPath);
        }

        [Fact]
        public void A_locked_zip_ahead_of_a_slow_zip_does_not_block_later_zips()
        {
            Directory.CreateDirectory(Culture("en-US"));
            WriteZip(Culture("en-US"), "SynthAenUS.zip", new Dictionary<string, byte[]> {
                ["900000000070/900000000070.htm"] = Page("none", "Invented locked page", "LOCKED_Word.") });
            var slow = new Dictionary<string, byte[]>();
            for (int i = 0; i < 20; i++) slow["900000000071/90000000071" + i.ToString("00") + ".htm"] = Page("none", "Invented slow " + i, "SLOW_Word.");
            WriteZip(Culture("en-US"), "SynthBenUS.zip", slow);
            WriteZip(Culture("en-US"), "SynthCenUS.zip", new Dictionary<string, byte[]> {
                ["900000000072/900000000072.htm"] = Page("none", "Invented fast page", "FAST_Word.") });
            var time = new FakeTime();
            var limits = time.Limits(5);
            using (new FileStream(Path.Combine(Culture("en-US"), "SynthAenUS.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                double start = time.Seconds;
                var first = Docs(limits).Search("FAST_Word", "tiaHelp");
                Assert.InRange(time.Seconds - start, 0, 5 + 1);
                Assert.Empty(first.Hits);
                Assert.Contains(first.Warnings, w => w.Contains("SynthBenUS.zip") && w.Contains("too large to index within the time budget"));
                start = time.Seconds;
                var second = Docs(limits).Search("FAST_Word", "tiaHelp");
                Assert.InRange(time.Seconds - start, 0, 5 + 1);
                Assert.Equal("Invented fast page", Assert.Single(second.Hits).Title);
                Assert.False(second.Help!.IndexComplete);
                Assert.Contains(second.Warnings, w => w.Contains("SynthAenUS.zip") && w.Contains("retried"));
            }
            var third = Docs(limits).Search("LOCKED_Word", "tiaHelp");
            Assert.True(third.Help!.IndexComplete);
            Assert.Single(third.Hits);
            Assert.Empty(Docs(limits).Search("SLOW_Word", "tiaHelp").Hits);
        }

        [Fact]
        public void A_used_up_page_regex_budget_skips_the_page()
        {
            WriteEnglishHelp();
            var result = Docs(new OfflineDocumentationLimits { PageRegexBudget = TimeSpan.Zero }).Search("PID_Compact", "tiaHelp");
            Assert.True(result.Help!.HelpAvailable);
            Assert.Empty(result.Hits);
            Assert.Contains(result.Warnings, w => w.Contains("900000000002.htm") && w.Contains("RegexMatchTimeoutException"));
        }

        [Fact]
        public void An_entry_name_with_invalid_path_characters_only_affects_that_entry()
        {
            Directory.CreateDirectory(Culture("en-US"));
            WriteZip(Culture("en-US"), "SynthOddenUS.zip", new Dictionary<string, byte[]> {
                ["900000000080/9000|<>\"0081.htm"] = Page("none", "Invented odd page", "ODD_Word."),
                ["900000000080/900000000082.htm"] = Page("none", "Invented even page", "EVEN_Word.") });
            var docs = Docs();
            var even = docs.Search("EVEN_Word", "tiaHelp");
            Assert.True(even.Help!.HelpAvailable);
            Assert.Single(even.Hits);
            var odd = docs.Search("ODD_Word", "tiaHelp");
            Assert.True(odd.Help!.HelpAvailable);
            Assert.Equal("9000|<>\"0081", Assert.Single(odd.Hits).PageId);
        }

        [Fact]
        public void Search_opens_each_segment_once_and_reads_only_hit_pages()
        {
            Directory.CreateDirectory(Culture("en-US"));
            for (int i = 0; i < 30; i++)
                WriteZip(Culture("en-US"), "SynthMany" + i.ToString("00") + "enUS.zip", new Dictionary<string, byte[]> {
                    ["9000000009" + i.ToString("00") + "/9000000009" + i.ToString("00") + ".htm"] =
                        Page("none", "Invented many " + i, "Invented COMMON_Word and UNIQ_" + i + "_Word.") });
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            Assert.Equal(30, Directory.GetFiles(index.CacheDirectory, "*.seg").Length);
            var one = Docs().Search("UNIQ_17_Word", "tiaHelp");
            Assert.Equal("Invented many 17", Assert.Single(one.Hits).Title);
            Assert.Equal(30, one.Help!.SegmentsOpened);
            Assert.Equal(1, one.Help.PagesLoaded);
            var common = Docs().Search("COMMON_Word", "tiaHelp", "en-US", 5);
            Assert.Equal(5, common.Hits.Count);
            Assert.Equal(30, common.Help!.SegmentsOpened);
            Assert.Equal(5, common.Help.PagesLoaded);
        }

        [Fact]
        public void A_partial_index_is_searchable()
        {
            WriteEnglishHelp();
            var time = new FakeTime();
            var first = Docs(time.Limits(2.5)).Search("PID_Compact", "tiaHelp");
            Assert.False(first.Help!.IndexComplete);
            Assert.Equal("900000000002", Assert.Single(first.Hits).PageId);
        }

        [Fact]
        public void A_small_zip_after_slow_or_locked_ones_is_never_marked_too_large()
        {
            Directory.CreateDirectory(Culture("en-US"));
            var slow = new Dictionary<string, byte[]>();
            for (int i = 0; i < 4; i++) slow["900000000075/90000000075" + i + ".htm"] = Page("none", "Invented medium " + i, "MEDIUM_Word.");
            WriteZip(Culture("en-US"), "SynthAenUS.zip", slow);
            WriteZip(Culture("en-US"), "SynthBenUS.zip", new Dictionary<string, byte[]> {
                ["900000000076/900000000076.htm"] = Page("none", "Invented locked page", "LOCKED_Word.") });
            WriteZip(Culture("en-US"), "SynthCenUS.zip", new Dictionary<string, byte[]> {
                ["900000000077/900000000077.htm"] = Page("none", "Invented small page", "SMALL_Word.") });
            var time = new FakeTime();
            var limits = time.Limits(4.5);
            using (new FileStream(Path.Combine(Culture("en-US"), "SynthBenUS.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var first = Docs(limits).Search("SMALL_Word", "tiaHelp");
                Assert.Single(first.Hits);
                var second = Docs(limits).Search("SMALL_Word", "tiaHelp");
                Assert.DoesNotContain(first.Warnings.Concat(second.Warnings), w => w.Contains("too large"));
            }
            var third = Docs(limits).Search("LOCKED_Word", "tiaHelp");
            Assert.True(third.Help!.IndexComplete);
            Assert.Single(third.Hits);
            Assert.Equal(4, Docs(limits).Search("MEDIUM_Word", "tiaHelp").Hits.Count);
        }

        [Theory]
        [InlineData("zero-filled")]
        [InlineData("huge counts")]
        [InlineData("section out of range")]
        [InlineData("term record out of range")]
        [InlineData("node record out of range")]
        public void A_damaged_segment_is_dropped_and_rebuilt_without_an_exception(string damage)
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            foreach (string segment in Directory.GetFiles(index.CacheDirectory, "*.seg"))
            {
                var bytes = File.ReadAllBytes(segment);
                long termIndex = BitConverter.ToInt64(bytes, 8), nodeIndex = BitConverter.ToInt64(bytes, 8 + 5 * 16);
                int nodes = BitConverter.ToInt32(bytes, 132);
                switch (damage)
                {
                    case "zero-filled": Array.Clear(bytes, 0, bytes.Length); break;
                    case "huge counts": BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 120); BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 128); break;
                    case "section out of range": BitConverter.GetBytes(long.MaxValue - 8).CopyTo(bytes, 8 + 2 * 16); break;
                    case "term record out of range":
                        for (int t = 0; t < BitConverter.ToInt32(bytes, 120); t++) BitConverter.GetBytes(long.MaxValue / 2)
                            .CopyTo(bytes, (int)termIndex + 20 * t);
                        break;
                    default:
                        for (int n = 0; n < nodes; n++) BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, (int)nodeIndex + 12 * n + 8);
                        break;
                }
                File.WriteAllBytes(segment, bytes);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var damaged = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 16 * 1024 * 1024, "No large allocation for a damaged segment.");
            Assert.Contains(damaged.Warnings, w => w.Contains("was damaged"));
            Assert.False(damaged.Help!.IndexComplete);
            // Damage found later (another segment probed for a chapter path) is repaired the same way, at most once per segment.
            var repaired = Docs().Search("PID_Compact", "tiaHelp");
            for (int round = 0; round < 3 && !repaired.Help!.IndexComplete; round++) repaired = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(repaired.Help!.IndexComplete);
            Assert.Equal("900000000002", repaired.Hits[0].PageId);
            Assert.Equal(new[] { "Synthetic engineering root", "Synthetic controllers" }, repaired.Hits[0].ChapterPath);
        }

        [Fact]
        public void A_truncated_segment_is_rebuilt_by_the_next_build()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            foreach (string segment in Directory.GetFiles(index.CacheDirectory, "*.seg"))
            {
                var bytes = File.ReadAllBytes(segment);
                File.WriteAllBytes(segment, bytes.Take(bytes.Length / 2).ToArray());
            }
            var result = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(result.Help!.IndexComplete);
            Assert.Equal(3, result.Help.ZipsRead);
            Assert.Equal("900000000002", Assert.Single(result.Hits).PageId);
        }

        [Fact]
        public void A_package_under_an_inner_node_of_another_zip_gets_the_full_chapter_path()
        {
            Directory.CreateDirectory(Culture("en-US"));
            WriteZip(Culture("en-US"), "SynthBaseenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] = Toc(("synthetic-inner-a", "Invented level A", "outside"), ("synthetic-inner-b", "Invented level B", "synthetic-inner-a"),
                    ("synthetic-inner-c", "Invented level C", "synthetic-inner-b")) });
            WriteZip(Culture("en-US"), "SynthPackenUS.zip", new Dictionary<string, byte[]> {
                ["Toc\\Default.xml"] =
                    Toc(("synthetic-pack-p", "Invented package", "synthetic-inner-c"), ("synthetic-pack-q", "Invented deep page", "synthetic-pack-p")),
                ["900000000090/900000000091.htm"] = Page("synthetic-pack-q", "Invented deep page", "DEEP_Word.") });
            var hit = Assert.Single(Docs().Search("DEEP_Word", "tiaHelp").Hits);
            Assert.Equal(new[] { "Invented level A", "Invented level B", "Invented level C", "Invented package" }, hit.ChapterPath);
        }

        [Fact]
        public void The_budget_is_wall_time_including_zip_reads()
        {
            Directory.CreateDirectory(Culture("en-US"));
            var big = new Dictionary<string, byte[]>();
            for (int i = 0; i < 5; i++) big["900000000095/90000000095" + i + ".htm"] = Page("none", "Invented big " + i, "BIG_Word.");
            WriteZip(Culture("en-US"), "SynthW0enUS.zip", big);
            for (int z = 1; z <= 3; z++)
                WriteZip(Culture("en-US"), "SynthW" + z + "enUS.zip", new Dictionary<string, byte[]> {
                    ["90000000009" + z + "/90000000009" + z + ".htm"] = Page("none", "Invented small " + z, "SMALL_Word.") });
            var time = new FakeTime();
            var limits = time.Limits(5, readSeconds: 3);
            var warnings = new List<string>();
            int calls = 0;
            OfflineHelpBuildResult build;
            do
            {
                double start = time.Seconds;
                build = Docs(limits).Help("en-US").Build();
                Assert.InRange(time.Seconds - start, 0, 5 + 3 + 1);
                warnings.AddRange(build.Warnings);
                calls++;
            }
            while (!build.IndexComplete && calls < 10);
            Assert.Equal(4, calls);
            Assert.Single(warnings.Distinct(), w => w.Contains("too large"));
            Assert.Contains(warnings, w => w.Contains("SynthW0enUS.zip") && w.Contains("too large to index within the time budget"));
            Assert.Equal(3, Docs(limits).Search("SMALL_Word", "tiaHelp").Hits.Count);
        }

        [Fact]
        public void An_unreadable_segment_is_skipped_without_aborting_the_search()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            var segments = Directory.GetFiles(index.CacheDirectory, "*.seg");
            var locks = segments.Select(s => new FileStream(s, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
            DocumentationSearchResult result;
            try { result = Docs().Search("PID_Compact", "tiaHelp"); }
            finally { foreach (var held in locks) held.Dispose(); }
            Assert.True(result.Help!.HelpAvailable);
            Assert.False(result.Help.IndexComplete);
            Assert.Empty(result.Hits);
            Assert.Contains(result.Warnings, w => w.Contains("could not be read now and was skipped"));
            Assert.Equal(segments.Length, Directory.GetFiles(index.CacheDirectory, "*.seg").Length);
            var later = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(later.Help!.IndexComplete);
            Assert.Equal(0, later.Help.ZipsRead);
            Assert.Single(later.Hits);
        }

        [Fact]
        public void Install_root_keys_are_normalised()
        {
            string parent = Path.Combine(root, "X"), install = Path.Combine(parent, "Portal V21");
            string key = OfflineHelpIndex.RootKey(install);
            Assert.Equal(key, OfflineHelpIndex.RootKey(install.ToLowerInvariant().Replace('\\', '/') + "/"));
            Assert.Equal(key, OfflineHelpIndex.RootKey(Path.Combine(parent, ".", "Sub", "..", "Portal V21")));
            Assert.NotEqual(key, OfflineHelpIndex.RootKey(Path.Combine(root, "Y", "Portal V21")));

            // A drive prefix and backslash-separated dot segments have these full-path semantics on Windows.
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(OfflineHelpIndex.RootKey(@"C:\X\Portal V21\"), OfflineHelpIndex.RootKey("c:/x/portal v21"));
                Assert.Equal(OfflineHelpIndex.RootKey(@"C:\X\Portal V21"), OfflineHelpIndex.RootKey(@"C:\X\.\Sub\..\Portal V21"));
                Assert.NotEqual(OfflineHelpIndex.RootKey(@"C:\X\Portal V21"), OfflineHelpIndex.RootKey(@"C:\Y\Portal V21"));
            }
        }

        // Fake wall time for the build budget: every indexed page costs one second, every zip read `readSeconds`.
        private sealed class FakeTime
        {
            internal double Seconds;

            internal OfflineDocumentationLimits Limits(double budgetSeconds, double readSeconds = 0) => new OfflineDocumentationLimits {
                BuildBudget = TimeSpan.FromSeconds(budgetSeconds),
                StartClock = () => { double start = Seconds; return () => TimeSpan.FromSeconds(Seconds - start); },
                AfterPage = () => Seconds += 1, AfterZipRead = () => Seconds += readSeconds };
        }

        [Fact]
        public void Corrupt_manifest_and_segments_are_rebuilt()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            File.WriteAllText(Path.Combine(index.CacheDirectory, OfflineHelpIndex.ManifestName), "{ not json");
            var rebuilt = index.Build();
            Assert.Contains(rebuilt.Warnings, w => w.Contains("corrupt"));
            Assert.Equal(3, rebuilt.ZipsRead);
            Assert.True(rebuilt.IndexComplete);

            foreach (string segment in Directory.GetFiles(index.CacheDirectory, "*.seg"))
            {
                var bytes = File.ReadAllBytes(segment);
                for (int i = 0; i < bytes.Length; i++) bytes[i] = 0xFF;
                File.WriteAllBytes(segment, bytes);
            }
            var damaged = Docs().Search("PID_Compact", "tiaHelp");
            Assert.Contains(damaged.Warnings, w => w.Contains("was damaged"));
            Assert.False(damaged.Help!.IndexComplete);
            var repaired = Docs().Search("PID_Compact", "tiaHelp");
            Assert.True(repaired.Help!.IndexComplete);
            Assert.Equal(3, repaired.Help.ZipsRead);
            Assert.Equal("900000000002", repaired.Hits[0].PageId);
        }

        [Fact]
        public void Manuals_give_heading_paths_and_rank_with_help()
        {
            WriteEnglishHelp();
            string manuals = Path.Combine(Data, "manuals");
            Directory.CreateDirectory(Path.Combine(manuals, "line1"));
            File.WriteAllText(Path.Combine(manuals, "guide.md"),
                "Intro text.\n# Commissioning\nGeneral steps.\n## Valves\nThe invented valve VLV_Main uses PID_Compact.\n```\n# not a heading " +
                    "VLV_Main\n```\n## Motors\nInvented motor text.\n",
                new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(manuals, "line1", "notes.txt"), "Plain invented notes about VLV_Main.");
            File.WriteAllText(Path.Combine(manuals, "ignored.pdf"), "VLV_Main");
            var result = Docs().Search("VLV_Main", "manuals");
            Assert.True(result.ManualsAvailable);
            Assert.Null(result.Help);
            Assert.Equal(2, result.Hits.Count);
            var section = result.Hits.Single(h => h.File == "guide.md");
            Assert.Equal("Valves", section.Title);
            Assert.Equal(new[] { "Commissioning" }, section.ChapterPath);
            Assert.Equal("L4", section.PageId);
            Assert.Contains(result.Hits, h => h.File == "line1/notes.txt" && h.Title == "notes");
            var merged = Docs().Search("PID_Compact", "all");
            Assert.Contains(merged.Hits, h => h.Source == "manuals");
            Assert.Contains(merged.Hits, h => h.Source == "tiaHelp");
            Assert.All(merged.Hits, h => Assert.True(h.Excerpt.Length <= 400));
        }

        [Fact]
        public void Missing_or_empty_manuals_are_silent()
        {
            var missing = Docs().Search("anything", "manuals");
            Assert.False(missing.ManualsAvailable);
            Assert.Empty(missing.Warnings);
            Assert.Empty(missing.Hits);
            Directory.CreateDirectory(Path.Combine(Data, "manuals", "empty"));
            var empty = Docs().Search("anything", "all");
            Assert.False(empty.ManualsAvailable);
            Assert.Empty(empty.Warnings);
            Assert.Equal(OfflineHelpIndex.LayoutNotRecognised, empty.Help!.Reason);
            Assert.False((bool)empty.ToJson()["manualsAvailable"]!);
        }

        [Fact]
        public void Unknown_layouts_and_cultures_are_reported()
        {
            Directory.CreateDirectory(Install);
            Assert.Equal(OfflineHelpIndex.LayoutNotRecognised, Docs().Search("x1", "tiaHelp").Help!.Reason);
            Assert.Equal(OfflineHelpIndex.InstallationNotFound, new OfflineDocumentation(null, "21", Data).Search("x1", "tiaHelp").Help!.Reason);
            WriteEnglishHelp();
            var other = Docs().Search("x1", "tiaHelp", "de-DE");
            Assert.False(other.Help!.HelpAvailable);
            Assert.Equal("help culture de-DE not installed; installed: en-US", other.Help.Reason);
            Assert.Throws<ArgumentException>(() => Docs().Search("x1", "tiaHelp", "..\\x"));
            Assert.Throws<ArgumentException>(() => Docs().Search("x1", "pdf"));
            Assert.Throws<ArgumentException>(() => Docs().Search("x1", "all", "en-US", 0));
        }

        [Fact]
        public void Network_paths_and_reparse_points_are_refused()
        {
            var unc = new OfflineDocumentation(@"\\server\share\Portal V21", "21", Data).Search("x1", "tiaHelp");
            Assert.False(unc.Help!.HelpAvailable);
            Assert.StartsWith("Help location refused", unc.Help.Reason);
            Assert.Throws<ArgumentException>(() => new OfflineDocumentation(Install, "21", @"\\server\share\data"));

            WriteEnglishHelp();
            string link = Path.Combine(root, "linked-install");
            CreateDirectoryLink(link, Install);
            var linked = Docs(install: link).Search("PID_Compact", "tiaHelp");
            Assert.False(linked.Help!.HelpAvailable);
            Assert.StartsWith("Help location refused", linked.Help.Reason);
            Assert.False(Directory.Exists(Path.Combine(Data, "cache")));

            Directory.CreateDirectory(Data);
            CreateDirectoryLink(Path.Combine(Data, "manuals"), Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName);
            File.WriteAllText(Path.Combine(root, "elsewhere", "secret.md"), "# Hidden\nVLV_Main");
            var manuals = Docs().Search("VLV_Main", "manuals");
            Assert.False(manuals.ManualsAvailable);
            Assert.Contains(manuals.Warnings, w => w.StartsWith("Manuals folder refused", StringComparison.Ordinal));
        }

        [Fact]
        public void Local_path_guard_and_package_store_give_the_fixed_outcomes()
        {
            Directory.CreateDirectory(Install);
            string link = Path.Combine(root, "store-link");
            CreateDirectoryLink(link, Install);
            const string Absolute = "An absolute local path is required. (Parameter 'p')";
            const string Linked = "Links and reparse points are prohibited. (Parameter 'path')";
            foreach (var absolute in new Func<string, string, string>[] { LocalPathGuard.Absolute, StandardPackageStore.Absolute })
            {
                Assert.Equal(Absolute, Outcome(() => absolute("relative\\x", "p")));
                Assert.Equal(Absolute, Outcome(() => absolute(@"\\server\share\x", "p")));
                Assert.Equal(Absolute, Outcome(() => absolute("C:x", "p")));
                Assert.Equal(Path.Combine(root, "b"), Outcome(() => absolute(Path.Combine(root, "a", "..", "b"), "p")));
            }
            foreach (var safe in new Action<string>[] { LocalPathGuard.Safe, StandardPackageStore.Safe })
            {
                Assert.Equal(Linked, Outcome(() => { safe(link); return "ok"; }));
                Assert.Equal(Linked, Outcome(() => { safe(Path.Combine(link, "child")); return "ok"; }));
                Assert.Equal("ok", Outcome(() => { safe(Path.Combine(Install, "x")); return "ok"; }));
                Assert.Equal("ok", Outcome(() => { safe(Path.Combine(root, "missing", "x")); return "ok"; }));
            }
            Assert.Equal(Linked, Outcome(() => LocalPathGuard.RequireLocal(Path.Combine(link, "x"), "p")));
            Assert.Equal(Absolute, Outcome(() => LocalPathGuard.RequireLocal(@"\\server\share\x", "p")));
            Assert.Equal(Path.GetFullPath(root), LocalPathGuard.RequireLocal(root, "p"));

            static string Outcome(Func<string> action)
            {
                try { return action(); }
                catch (ArgumentException ex) { return ex.Message; }
            }
        }

        [Fact]
        public void Zips_with_too_many_entries_are_skipped_and_reported()
        {
            WriteEnglishHelp();
            var many = new Dictionary<string, byte[]>();
            for (int i = 0; i < 25; i++) many["900000000030/9000000003" + i.ToString("00") + ".htm"] =
                Page("none", "Invented crowd " + i, "Invented CROWD_Item text.");
            WriteZip(Culture("en-US"), "SynthCrowdenUS.zip", many);
            var limits = new OfflineDocumentationLimits { MaximumEntriesPerZip = 20 };
            var result = Docs(limits).Search("CROWD_Item", "tiaHelp");
            Assert.Empty(result.Hits);
            Assert.Contains(result.Warnings, w => w.Contains("SynthCrowdenUS.zip") && w.Contains("more than 20 entries"));
            Assert.True(result.Help!.IndexComplete);
            Assert.Single(Docs(limits).Search("PID_Compact", "tiaHelp").Hits);
        }

        [Fact]
        public void An_entry_whose_header_understates_its_size_is_skipped_on_the_bytes_actually_read()
        {
            Directory.CreateDirectory(Culture("en-US"));
            WriteZip(Culture("en-US"), "SynthLieenUS.zip", new Dictionary<string, byte[]> {
                ["900000000040/900000000040.htm"] = Page("none", "Invented honest page", "Invented HONEST_Text."),
                ["900000000040/900000000041.htm"] = Encoding.UTF8.GetBytes(new string('a', 4 * 1024 * 1024)) });
            string zip = Path.Combine(Culture("en-US"), "SynthLieenUS.zip");
            DeclareUncompressedSize(zip, "900000000040/900000000041.htm", 1000);
            using (var archive = ZipFile.OpenRead(zip))
            {
                var lying = archive.GetEntry("900000000040/900000000041.htm")!;
                Assert.Equal(1000, lying.Length);
                Assert.True(lying.Length <= 100L * lying.CompressedLength, "The declared sizes pass the header checks.");
            }
            var result = Docs().Search("HONEST_Text", "tiaHelp");
            Assert.Equal("900000000040", Assert.Single(result.Hits).PageId);
            // net10 stops the entry stream at the declared size (or throws); the counted read below is what protects net48. Either way the
            // index holds at most the declared bytes of the lying entry.
            var index = Docs().Help("en-US");
            // The lying entry yields at most 1000 characters (a full read would store 16 KiB of excerpt text in the segment).
            Assert.True(Directory.GetFiles(index.CacheDirectory, "*.seg").Sum(p => new FileInfo(p).Length) < 8 * 1024);
            if (result.Help!.Pages == 1)
                Assert.Contains(result.Warnings, w => w.StartsWith("Skipped entry SynthLieenUS.zip/900000000040/900000000041.htm", StringComparison.Ordinal));
        }

        [Fact]
        public void The_counted_read_stops_on_actual_bytes_not_the_header()
        {
            var output = new MemoryStream(new byte[1024 * 1024]);
            var budget = new OfflineHelpIndex.ZipBudget { Remaining = 256L * 1024 * 1024 };
            Assert.Null(OfflineHelpIndex.ReadCounted(output, 4L * 1024 * 1024, 100L * 1000, budget, out long actual));
            Assert.InRange(actual, 100_001, 100_000 + 81_920);
            Assert.True(output.Position < output.Length, "The read stops early instead of draining the stream.");
            output.Position = 0;
            Assert.Null(OfflineHelpIndex.ReadCounted(output, 64 * 1024, long.MaxValue, budget, out actual));
            Assert.InRange(actual, 64 * 1024 + 1, 64 * 1024 + 81_920);
            output.Position = 0;
            var small = new OfflineHelpIndex.ZipBudget { Remaining = 10_000 };
            Assert.Null(OfflineHelpIndex.ReadCounted(output, long.MaxValue, long.MaxValue, small, out _));
            Assert.True(small.Exhausted);
            output.Position = 0;
            Assert.Equal(1024 * 1024, OfflineHelpIndex.ReadCounted(output, 4L * 1024 * 1024, 100L * 1024 * 1024,
                new OfflineHelpIndex.ZipBudget { Remaining = 2L * 1024 * 1024 }, out _)!.Length);
        }

        [Fact]
        public void A_zip_stops_at_its_decompression_budget()
        {
            Directory.CreateDirectory(Culture("en-US"));
            var entries = new Dictionary<string, byte[]>();
            for (int i = 0; i < 4; i++)
            {
                var words = new StringBuilder();
                while (words.Length < 60_000)
                    words.Append("w").Append(System.Security.Cryptography.RandomNumberGenerator.GetInt32(1_000_000)).Append(' ');
                entries["900000000050/90000000005" + i + ".htm"] = Page("none", "Invented budget " + i, "BUDGET_Word " + words);
            }
            WriteZip(Culture("en-US"), "SynthBudgetenUS.zip", entries);
            var limits = new OfflineDocumentationLimits { MaximumZipDecompressedBytes = 150_000 };
            var result = Docs(limits).Search("BUDGET_Word", "tiaHelp");
            Assert.InRange(result.Help!.Pages, 1, 2);
            Assert.Contains(result.Warnings, w => w.Contains("SynthBudgetenUS.zip") && (w.Contains("150000 bytes decompressed")
                || w.Contains("decompression budget of 150000 bytes")));
        }

        [Fact]
        public void A_locked_zip_is_skipped_and_retried_later()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            OfflineHelpBuildResult first;
            using (new FileStream(Path.Combine(Culture("en-US"), "SynthMiscenUS.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
                first = index.Build();
            Assert.False(first.IndexComplete);
            Assert.Equal(2, first.ZipsIndexed);
            Assert.Contains(first.Warnings, w => w.Contains("SynthMiscenUS.zip") && w.Contains("retried"));
            var second = index.Build();
            Assert.True(second.IndexComplete);
            Assert.Equal(1, second.ZipsRead);
        }

        [Fact]
        public void A_blocked_manifest_replace_keeps_the_old_manifest_and_reports_incomplete()
        {
            WriteEnglishHelp();
            var index = Docs().Help("en-US");
            Assert.True(index.Build().IndexComplete);
            WriteZip(Culture("en-US"), "SynthMiscenUS.zip", new Dictionary<string, byte[]> {
                ["900000000010/900000000010.htm"] = Page("none", "Invented lamps", "Changed invented text about LAMP_Test.") });
            string manifest = Path.Combine(index.CacheDirectory, OfflineHelpIndex.ManifestName);
            string before = File.ReadAllText(manifest);
            DocumentationSearchResult blocked;
            var limits = new OfflineDocumentationLimits();
            // Windows denies replacement while the reader is open. POSIX permits that rename, so inject the I/O failure at the same operation.
            if (!OperatingSystem.IsWindows())
                limits.ReplaceManifest = (_, _) => throw new IOException("Manifest replacement blocked.");
            using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
                blocked = Docs(limits).Search("LAMP_Test", "tiaHelp");
            Assert.False(blocked.Help!.IndexComplete);
            Assert.Contains(blocked.Warnings, w => w.Contains("manifest could not be updated"));
            Assert.Equal(before, File.ReadAllText(manifest));
            Assert.Empty(Directory.GetFiles(index.CacheDirectory, "*.tmp"));
            var repaired = Docs().Search("LAMP_Test", "tiaHelp");
            Assert.True(repaired.Help!.IndexComplete);
            Assert.Single(repaired.Hits);
        }

        [Fact]
        public void A_linked_cache_folder_is_refused_without_an_exception()
        {
            WriteEnglishHelp();
            string cache = Docs().Help("en-US").CacheDirectory;
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            CreateDirectoryLink(cache, Directory.CreateDirectory(Path.Combine(root, "cache-elsewhere")).FullName);
            var result = Docs().Search("PID_Compact", "tiaHelp");
            Assert.False(result.Help!.HelpAvailable);
            Assert.StartsWith("Help index location refused", result.Help.Reason);
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root, "cache-elsewhere")));
        }

        [Fact]
        public void Linked_culture_folders_are_not_listed()
        {
            WriteEnglishHelp();
            CreateDirectoryLink(Culture("de-DE"), Culture("en-US"));
            Assert.Equal(new[] { "en-US" }, OfflineHelpIndex.InstalledCultures(Install));
            var linked = Docs().Search("x1", "tiaHelp", "de-DE");
            Assert.StartsWith("Help location refused", linked.Help!.Reason);
        }

        [Fact]
        public void Two_install_roots_of_one_release_keep_separate_indexes()
        {
            WriteEnglishHelp();
            string other = Path.Combine(root, "Portal V21 copy");
            Directory.CreateDirectory(Path.Combine(other, "Help", "en-US"));
            foreach (string zip in Directory.GetFiles(Culture("en-US")))
                File.Copy(zip, Path.Combine(other, "Help", "en-US", Path.GetFileName(zip)));
            Assert.Equal(3, Docs().Help("en-US").Build().ZipsRead);
            Assert.Equal(3, Docs(install: other).Help("en-US").Build().ZipsRead);
            Assert.NotEqual(Docs().Help("en-US").CacheDirectory, Docs(install: other).Help("en-US").CacheDirectory);
            var again = Docs().Help("en-US").Build();
            Assert.Equal(0, again.ZipsRead);
            Assert.True(again.IndexComplete);
        }

        [Fact]
        public void Markdown_headings_are_parsed_in_linear_time()
        {
            Assert.True(ManualIndex.TryHeading("## Valves ##", out int level, out string title));
            Assert.Equal((2, "Valves"), (level, title));
            Assert.True(ManualIndex.TryHeading("# C# notes", out _, out title));
            Assert.Equal("C# notes", title);
            Assert.False(ManualIndex.TryHeading("#NoSpace", out _, out _));
            Assert.False(ManualIndex.TryHeading("####### seven", out _, out _));
            string manuals = Path.Combine(Data, "manuals");
            Directory.CreateDirectory(manuals);
            string spaces = new string(' ', 3000);
            File.WriteAllText(Path.Combine(manuals, "spaces.md"),
                "#" + spaces + "x" + spaces + "#" + spaces + "\n#" + spaces + "\n" + "## " + spaces + "#" + spaces + "y\nSPACE_Word\n");
            var clock = Stopwatch.StartNew();
            var result = Docs().Search("SPACE_Word", "manuals");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), clock.Elapsed.ToString());
            Assert.Single(result.Hits);
        }

        // Six zips named A-F with three pages each; page n of zip X holds the word "<X>PAGE<n>_Word".
        private void WriteCapHelp()
        {
            Directory.CreateDirectory(Culture("en-US"));
            foreach (char zip in "ABCDEF") WriteCapZip(zip, 3);
        }

        private void WriteCapZip(char zip, int pages)
        {
            var entries = new Dictionary<string, byte[]>();
            for (int i = 1; i <= pages; i++)
                entries["90000000008" + zip + "/90000000008" + i + ".htm"] = Page("none", "Invented page " + zip + i,
                    zip + "PAGE" + i + "_Word " + new string('x', 400) + ".");
            WriteZip(Culture("en-US"), "Synth" + zip + "enUS.zip", entries);
        }

        private JsonObject IndexOf(OfflineDocumentationLimits limits, out DocumentationSearchResult result, string query = "APAGE1_Word")
        {
            result = Docs(limits).Search(query, "tiaHelp");
            return result.ToJson()["helpIndex"]!.AsObject();
        }

        private static void AssertReason(string reason, bool retryable, DocumentationSearchResult result)
        {
            var json = result.ToJson();
            Assert.False((bool)json["indexComplete"]!);
            Assert.Equal(reason, (string?)json["helpIndex"]!["reason"]);
            Assert.Equal(retryable, (bool?)json["helpIndex"]!["retryable"]);
        }

        // Index size of the first `zips` zips plus some room for a part of the next one.
        private long SizeCapInsideZip(int zips)
        {
            var sizes = new List<long>();
            foreach (char zip in "ABCDEF".Substring(0, zips))
            {
                string only = Path.Combine(root, "measure-" + zip, "Portal V21");
                string folder = Directory.CreateDirectory(Path.Combine(only, "Help", "en-US")).FullName;
                File.Copy(Path.Combine(Culture("en-US"), "Synth" + zip + "enUS.zip"), Path.Combine(folder, "Synth" + zip + "enUS.zip"));
                sizes.Add(Docs(install: only).Help("en-US").Build().IndexBytes);
            }
            return sizes.Sum() + sizes[0] / 2;
        }

        [Fact]
        public void A_complete_index_gives_its_size_and_limits_without_a_reason()
        {
            WriteCapHelp();
            var index = IndexOf(new OfflineDocumentationLimits(), out var result);
            Assert.True(result.Help!.IndexComplete);
            Assert.False(index.ContainsKey("reason"));
            Assert.False(index.ContainsKey("retryable"));
            Assert.Equal(result.Help.IndexBytes, (long?)index["indexBytes"]);
            Assert.True(result.Help.IndexBytes > 0);
            Assert.Equal(1024L * 1024 * 1024, (long?)index["indexBytesLimit"]);
            Assert.Equal(300_000, (int?)index["pagesLimit"]);
        }

        [Fact]
        public void A_used_up_time_budget_is_retryable()
        {
            WriteCapHelp();
            var limits = new FakeTime().Limits(4);
            IndexOf(limits, out var first);
            AssertReason("time-budget", true, first);
            Assert.Equal(1, first.Help!.ZipsIndexed);
            IndexOf(limits, out var second);
            AssertReason("time-budget", true, second);
            Assert.True(second.Help!.ZipsIndexed > first.Help.ZipsIndexed);
            // The budget also ends inside the last missing zip.
            for (int i = 0; i < 10 && !second.Help!.IndexComplete; i++)
            {
                AssertReason("time-budget", true, second);
                IndexOf(limits, out second);
            }
            Assert.True(second.Help!.IndexComplete);
        }

        [Fact]
        public void The_size_cap_is_not_retryable_and_a_raised_cap_completes_the_cut_off_zip()
        {
            WriteCapHelp();
            long cap = SizeCapInsideZip(2);
            var limits = new OfflineDocumentationLimits { MaximumIndexBytes = cap };
            var index = IndexOf(limits, out var first);
            AssertReason("index-size-limit", false, first);
            // D-F are read once to learn that none of their pages fits; they do not count as indexed.
            Assert.Equal(6, first.Help!.ZipsRead);
            Assert.Equal(3, first.Help.ZipsIndexed);
            Assert.InRange(first.Help.IndexBytes, 1, cap);
            Assert.Equal(cap, (long?)index["indexBytesLimit"]);
            Assert.Contains(first.Warnings, w => w == "Help index size cap of " + cap + " bytes reached.");
            Assert.Single(first.Hits);
            for (int i = 0; i < 3; i++)
            {
                IndexOf(limits, out var again);
                AssertReason("index-size-limit", false, again);
                Assert.Equal(0, again.Help!.ZipsRead);
                Assert.Equal(first.Help.ZipsIndexed, again.Help.ZipsIndexed);
                Assert.Equal(first.Help.IndexBytes, again.Help.IndexBytes);
                Assert.Equal(first.Warnings, again.Warnings);
            }
            IndexOf(limits, out var lost, "CPAGE3_Word");
            Assert.Empty(lost.Hits);

            // Zips A and B are kept; C (cut off) and D-F are read.
            IndexOf(new OfflineDocumentationLimits(), out var raised, "CPAGE3_Word");
            Assert.True(raised.Help!.IndexComplete);
            Assert.Equal(4, raised.Help.ZipsRead);
            Assert.Equal(18, raised.Help.Pages);
            Assert.Single(raised.Hits);
            Assert.Empty(raised.Warnings);
            IndexOf(new OfflineDocumentationLimits(), out var settled);
            Assert.Equal(0, settled.Help!.ZipsRead);
            Assert.Equal(6, Directory.GetFiles(Docs().Help("en-US").CacheDirectory, "*.seg").Length);

            // A lower cap keeps the complete index usable.
            IndexOf(limits, out var lowered, "FPAGE3_Word");
            Assert.True(lowered.Help!.IndexComplete);
            Assert.Single(lowered.Hits);
        }

        [Fact]
        public void The_cut_off_part_stays_searchable_until_its_replacement_is_written()
        {
            WriteCapHelp();
            IndexOf(new OfflineDocumentationLimits { MaximumPages = 8 }, out var first, "CPAGE2_Word");
            AssertReason("index-page-limit", false, first);
            Assert.Single(first.Hits);
            using (new FileStream(Path.Combine(Culture("en-US"), "SynthCenUS.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                IndexOf(new OfflineDocumentationLimits(), out var locked, "CPAGE2_Word");
                AssertReason("file-unavailable", true, locked);
                Assert.Single(locked.Hits);
                Assert.Equal(3, locked.Help!.ZipsRead);
            }
            IndexOf(new OfflineDocumentationLimits(), out var complete, "CPAGE3_Word");
            Assert.True(complete.Help!.IndexComplete);
            Assert.Equal(1, complete.Help.ZipsRead);
            Assert.Single(complete.Hits);
        }

        [Theory]
        [InlineData(6)]
        [InlineData(8)]
        public void The_page_cap_is_not_retryable(int pages)
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumPages = pages };
            IndexOf(limits, out var first);
            AssertReason("index-page-limit", false, first);
            Assert.Equal(pages, first.Help!.Pages);
            Assert.Contains(first.Warnings, w => w == "Help index page cap " + pages + " reached.");
            IndexOf(limits, out var second);
            AssertReason("index-page-limit", false, second);
            Assert.Equal(0, second.Help!.ZipsRead);
            Assert.Equal(first.Warnings, second.Warnings);
        }

        [Fact]
        public void A_cap_inside_the_last_zip_stays_incomplete_on_later_calls()
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumPages = 17 };
            for (int i = 0; i < 2; i++)
            {
                IndexOf(limits, out var result);
                AssertReason("index-page-limit", false, result);
                Assert.Equal(6, result.Help!.ZipsIndexed);
            }
        }

        [Fact]
        public void A_locked_zip_is_retryable_unless_the_cap_is_reached()
        {
            WriteCapHelp();
            using (new FileStream(Path.Combine(Culture("en-US"), "SynthAenUS.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                IndexOf(new OfflineDocumentationLimits { MaximumPages = 8 }, out var capped);
                AssertReason("index-page-limit", false, capped);
                IndexOf(new OfflineDocumentationLimits(), out var below);
                AssertReason("file-unavailable", true, below);
                Assert.Equal(5, below.Help!.ZipsIndexed);
            }
            IndexOf(new OfflineDocumentationLimits(), out var complete);
            Assert.True(complete.Help!.IndexComplete);
        }

        [Fact]
        public void An_index_held_by_another_process_is_busy_unless_the_cap_is_reached()
        {
            WriteCapHelp();
            var capped = new OfflineDocumentationLimits { MaximumPages = 8 };
            IndexOf(capped, out _);
            using (new FileStream(Path.Combine(Docs().Help("en-US").CacheDirectory, "build.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None))
            {
                IndexOf(new OfflineDocumentationLimits(), out var busy);
                AssertReason("busy", true, busy);
                Assert.Equal(0, busy.Help!.ZipsRead);
                Assert.Single(busy.Hits);
                IndexOf(capped, out var atCap);
                AssertReason("index-page-limit", false, atCap);
            }
        }

        [Fact]
        public void A_manifest_that_cannot_be_saved_is_not_retryable()
        {
            WriteCapHelp();
            IndexOf(new OfflineDocumentationLimits(), out _);
            WriteCapZip('F', 2);
            IndexOf(new OfflineDocumentationLimits { ReplaceManifest = (_, _) => throw new IOException("Manifest replacement blocked.") }, out var blocked);
            AssertReason("cache-unavailable", false, blocked);
        }

        [Fact]
        public void A_damaged_segment_is_retryable_even_at_the_cap()
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumPages = 8 };
            IndexOf(limits, out _);
            string segment = Directory.GetFiles(Docs().Help("en-US").CacheDirectory, "*.seg")[0];
            byte[] bytes = File.ReadAllBytes(segment);
            bytes[0] = 0;
            File.WriteAllBytes(segment, bytes);
            IndexOf(limits, out var damaged);
            AssertReason("file-unavailable", true, damaged);
            IndexOf(limits, out var rebuilt);
            AssertReason("index-page-limit", false, rebuilt);
            Assert.Equal(8, rebuilt.Help!.Pages);
        }

        [Fact]
        public void A_zip_changed_at_the_size_cap_is_indexed_again()
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumIndexBytes = SizeCapInsideZip(2) };
            IndexOf(limits, out _);
            WriteZip(Culture("en-US"), "SynthAenUS.zip", new Dictionary<string, byte[]> {
                ["900000000080/900000000080.htm"] = Page("none", "Invented changed page", "CHANGED_Word.") });
            for (int i = 0; i < 10; i++)
            {
                IndexOf(limits, out var result, "CHANGED_Word");
                Assert.Single(result.Hits);
                AssertReason("index-size-limit", false, result);
                if (i > 0) Assert.Equal(0, result.Help!.ZipsRead);
            }
        }

        // 51 zips of 1-30 pages with word lists of different length, as in real help.
        private void WriteVariedHelp()
        {
            Directory.CreateDirectory(Culture("en-US"));
            uint state = 35;
            int Next(int from, int to) => from + (int)((state = state * 1664525 + 1013904223) / 65536 % (uint)(to - from));
            for (int zip = 0; zip < 51; zip++)
            {
                var entries = new Dictionary<string, byte[]>();
                int pages = Next(1, 31);
                for (int i = 0; i < pages; i++)
                {
                    string body = string.Join(" ", Enumerable.Range(0, Next(40, 600)).Select(_ => "word" + Next(0, 3000)));
                    entries["9000000001" + zip.ToString("00") + "/9000000001" + i.ToString("00") + ".htm"] = Page("none", "Varied " + zip + " " + i, body);
                }
                WriteZip(Culture("en-US"), "Varied" + zip.ToString("00") + "enUS.zip", entries);
            }
        }

        private OfflineHelpBuildResult Build(OfflineDocumentationLimits limits) => Docs(limits).Help("en-US").Build();

        [Theory]
        [InlineData(105)]
        [InlineData(100)]
        [InlineData(50)]
        [InlineData(10)]
        public void The_size_cap_is_measured_in_real_segment_bytes(int percent)
        {
            WriteVariedHelp();
            var full = Build(new OfflineDocumentationLimits());
            Assert.True(full.IndexComplete);
            string cache = Docs().Help("en-US").CacheDirectory;
            foreach (bool midProgress in new[] { false, true })
            {
                Directory.Delete(cache, true);
                var limits = new OfflineDocumentationLimits { MaximumIndexBytes = full.IndexBytes * percent / 100 };
                if (midProgress) WriteManifestOf450(limits, percent < 50 ? 4 : 10);
                var first = Build(limits);
                Assert.InRange(first.IndexBytes, 1, limits.MaximumIndexBytes);
                Assert.Equal(Directory.GetFiles(cache, "*.seg").Sum(f => new FileInfo(f).Length), Build(limits).IndexBytes);
                if (percent >= 100)
                {
                    Assert.Equal(51, first.ZipsIndexed);
                    Assert.Equal(full.Pages, first.Pages);
                    Assert.True(first.IndexComplete);
                }
                else
                {
                    Assert.Equal("index-size-limit", first.IncompleteReason);
                    // Less than the smallest page that was left out is free, so the index is full to within a page.
                    Assert.True(limits.MaximumIndexBytes - first.IndexBytes < 4096, (limits.MaximumIndexBytes - first.IndexBytes) + " bytes free");
                    var again = Build(limits);
                    Assert.Equal(0, again.ZipsRead);
                    Assert.Equal(first.Pages, again.Pages);
                    Assert.Equal(first.IncompleteReason, again.IncompleteReason);
                }
            }
        }

        // An index that 4.5.0 left in mid-progress: some zips, every third of them recorded as cut off with nothing indexed, no cut field.
        private void WriteManifestOf450(OfflineDocumentationLimits limits, int zips)
        {
            int read = 0;
            using var stop = new CancellationTokenSource();
            var partial = new OfflineDocumentationLimits { AfterZipRead = () => { if (++read == zips) stop.Cancel(); } };
            Assert.Throws<OperationCanceledException>(() => Docs(partial).Help("en-US").Build(stop.Token));
            string path = Path.Combine(Docs().Help("en-US").CacheDirectory, OfflineHelpIndex.ManifestName);
            var manifest = JsonNode.Parse(File.ReadAllText(path))!;
            int at = 0;
            foreach (var zip in manifest["zips"]!.AsArray().Select(z => z!.AsObject()))
            {
                if (at++ % 3 != 0) continue;
                File.Delete(Path.Combine(Docs().Help("en-US").CacheDirectory, (string)zip["segment"]!));
                zip["segment"] = ""; zip["pages"] = 0; zip["bytes"] = 0L;
                zip["skipped"] = new JsonArray("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached in " + (string)zip["name"]! + ".");
            }
            File.WriteAllText(path, manifest.ToJsonString());
        }

        [Fact]
        public void A_zip_whose_next_page_is_too_large_does_not_block_smaller_zips()
        {
            WriteCapHelp();
            WriteZip(Culture("en-US"), "SynthBenUS.zip", new Dictionary<string, byte[]> {
                ["900000000081/900000000081.htm"] = Page("none", "Invented large page",
                    string.Join(" ", Enumerable.Range(0, 3000).Select(i => "LARGE" + i))) });
            var limits = new OfflineDocumentationLimits { MaximumIndexBytes = SizeCapInsideZip(1) * 5 };
            IndexOf(limits, out var result, "FPAGE3_Word");
            AssertReason("index-size-limit", false, result);
            Assert.Single(result.Hits);
            Assert.Equal(5, result.Help!.ZipsIndexed);
            IndexOf(limits, out var again);
            Assert.Equal(0, again.Help!.ZipsRead);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_cut_off_zip_is_completed_when_other_zips_shrink_or_disappear(bool delete)
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumIndexBytes = SizeCapInsideZip(5) };
            IndexOf(limits, out var cut, "FPAGE3_Word");
            AssertReason("index-size-limit", false, cut);
            Assert.Empty(cut.Hits);
            if (delete) File.Delete(Path.Combine(Culture("en-US"), "SynthAenUS.zip"));
            else WriteCapZip('A', 1);
            IndexOf(limits, out var completed, "FPAGE3_Word");
            Assert.True(completed.Help!.IndexComplete);
            Assert.Single(completed.Hits);
        }

        [Fact]
        public void A_cache_that_cannot_be_locked_stays_cache_unavailable_after_the_search()
        {
            WriteCapHelp();
            string cache = Directory.CreateDirectory(Docs().Help("en-US").CacheDirectory).FullName;
            string lockFile = Path.Combine(cache, "build.lock");
            File.WriteAllText(lockFile, "");
            File.SetAttributes(lockFile, FileAttributes.ReadOnly);
            try
            {
                IndexOf(new OfflineDocumentationLimits(), out var result);
                AssertReason("cache-unavailable", false, result);
            }
            finally { File.SetAttributes(lockFile, FileAttributes.Normal); }
        }

        [Fact]
        public void Failed_segment_writes_are_not_hidden_by_the_time_budget()
        {
            WriteCapHelp();
            var limits = new FakeTime().Limits(4);
            limits.MoveSegment = (_, _) => throw new IOException("Segment blocked.");
            for (int i = 0; i < 3; i++)
            {
                IndexOf(limits, out var result);
                AssertReason("cache-unavailable", false, result);
                Assert.Equal(0, result.Help!.ZipsIndexed);
                Assert.Contains(result.Warnings, w => w.Contains("SynthAenUS.zip") && w.Contains("could not be written"));
                Assert.DoesNotContain(result.Warnings, w => w.Contains("retried"));
            }
            // With progress in the same call the budget is the reason.
            int moves = 0;
            limits = new FakeTime().Limits(8);
            limits.MoveSegment = (temp, target) => { if (target == null || moves++ < 4) throw new IOException("Segment blocked."); File.Move(temp, target); };
            IndexOf(limits, out var progress);
            AssertReason("time-budget", true, progress);
            Assert.True(progress.Help!.ZipsIndexed > 0);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void One_blocked_segment_among_written_ones_is_retryable_until_a_call_writes_nothing(bool permanent)
        {
            WriteCapHelp();
            // The second zip's four attempts fail, in later calls every attempt.
            int moves = 0;
            var limits = new OfflineDocumentationLimits { MoveSegment = (temp, target) => {
                if (moves++ is >= 1 and <= 4) throw new IOException("Segment blocked.");
                File.Move(temp, target); } };
            IndexOf(limits, out var first);
            AssertReason("file-unavailable", true, first);
            Assert.Equal(5, first.Help!.ZipsIndexed);
            Assert.Contains(first.Warnings, w => w.Contains("SynthBenUS.zip") && w.Contains("could not be written now"));
            if (permanent) limits.MoveSegment = (_, _) => throw new IOException("Segment blocked.");
            IndexOf(limits, out var second);
            if (permanent) AssertReason("cache-unavailable", false, second);
            else Assert.True(second.Help!.IndexComplete);
        }

        [Fact]
        public void A_briefly_locked_segment_is_written_in_the_same_call()
        {
            WriteCapHelp();
            int moves = 0;
            var limits = new OfflineDocumentationLimits {
                MoveSegment = (temp, target) => { if (moves++ < 2) throw new IOException("Scanner."); File.Move(temp, target); } };
            IndexOf(limits, out var result);
            Assert.True(result.Help!.IndexComplete);
            Assert.Empty(result.Warnings);
        }

        // The 4.5.0 manifest has no cut fields, only the entry's warning.
        [Fact]
        public void A_capped_index_written_by_4_5_0_is_recognised_and_continued()
        {
            WriteCapHelp();
            var limits = new OfflineDocumentationLimits { MaximumIndexBytes = SizeCapInsideZip(2) };
            IndexOf(limits, out var first);
            string path = Path.Combine(Docs().Help("en-US").CacheDirectory, OfflineHelpIndex.ManifestName);
            var manifest = JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var zip in manifest["zips"]!.AsArray())
                foreach (string field in new[] { "cutBytes" }) zip!.AsObject().Remove(field);
            File.WriteAllText(path, manifest.ToJsonString());
            // The cut-off zips are read once more, because 4.5.0 did not say how much room they need.
            IndexOf(limits, out var capped);
            AssertReason("index-size-limit", false, capped);
            Assert.Equal(first.Help!.ZipsIndexed, capped.Help!.ZipsIndexed);
            Assert.Equal(first.Help.Pages, capped.Help.Pages);
            IndexOf(limits, out var again);
            AssertReason("index-size-limit", false, again);
            Assert.Equal(0, again.Help!.ZipsRead);
            IndexOf(new OfflineDocumentationLimits(), out var raised, "CPAGE3_Word");
            Assert.True(raised.Help!.IndexComplete);
            Assert.Equal(4, raised.Help.ZipsRead);
            Assert.Single(raised.Hits);
        }

        [Fact]
        public void A_locked_manual_is_a_warning()
        {
            string manuals = Path.Combine(Data, "manuals");
            Directory.CreateDirectory(manuals);
            File.WriteAllText(Path.Combine(manuals, "locked.md"), "# Locked\nLOCK_Word");
            File.WriteAllText(Path.Combine(manuals, "open.md"), "# Open\nLOCK_Word");
            DocumentationSearchResult result;
            using (new FileStream(Path.Combine(manuals, "locked.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                result = Docs().Search("LOCK_Word", "manuals");
            Assert.Equal("open.md", Assert.Single(result.Hits).File);
            Assert.Contains(result.Warnings, w => w.StartsWith("Skipped unreadable manual locked.md", StringComparison.Ordinal));
        }

        // Rewrites the uncompressed size of one entry in its local header (offset 22) and central directory header (offset 24).
        private static void DeclareUncompressedSize(string zip, string entryName, uint size)
        {
            byte[] bytes = File.ReadAllBytes(zip);
            byte[] name = Encoding.UTF8.GetBytes(entryName);
            int patched = 0;
            for (int at = 0; at + 46 <= bytes.Length; at++)
            {
                uint signature = BitConverter.ToUInt32(bytes, at);
                int nameOffset = signature == 0x04034b50 ? 30 : signature == 0x02014b50 ? 46 : -1;
                if (nameOffset < 0) continue;
                int nameLength = BitConverter.ToUInt16(bytes, at + (signature == 0x04034b50 ? 26 : 28));
                if (nameLength != name.Length || at + nameOffset + nameLength > bytes.Length
                    || !bytes.Skip(at + nameOffset).Take(nameLength).SequenceEqual(name)) continue;
                BitConverter.GetBytes(size).CopyTo(bytes, at + (signature == 0x04034b50 ? 22 : 24));
                patched++;
            }
            Assert.Equal(2, patched);
            File.WriteAllBytes(zip, bytes);
        }


        private static byte[] Toc(params (string Id, string Title, string Parent)[] nodes)
        {
            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Toc xmlns=\"urn:synthetic:toc\">");
            int order = 0;
            foreach (var node in nodes)
                xml.Append("<Node id=\"").Append(node.Id).Append("\" title=\"").Append(node.Title).Append("\" lang=\"en\" parentid=\"").Append(node.Parent)
                    .Append("\" tocorder=\"").Append(++order).Append("\" isdefault=\"false\" flags=\"0\" />");
            xml.Append("</Toc>");
            return new UTF8Encoding(false).GetBytes(xml.ToString());
        }

        // XHTML topic page with a UTF-8 BOM, head metadata naming the Toc node, and HTML entities that a DTD-less XML parser would reject.
        private static byte[] Page(string tocId, string title, string body) => new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<html xmlns=\"http://www.w3.org/1999/xhtml\"><head>"
            + "<meta name=\"synthetic-a\" content=\"en-US\" /><meta name=\"synthetic-b\" content=\"" + tocId + "\" />"
            + "<title>" + title + "</title><style>p { color: red; }</style></head><body><h1>" + title + "</h1><p>" + body
            + "</p><p>Invented&nbsp;footer &amp; note</p></body></html>")).ToArray();

        private static void WriteZip(string directory, string name, Dictionary<string, byte[]> entries)
        {
            string path = Path.Combine(directory, name);
            if (File.Exists(path)) File.Delete(path);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (var entry in entries)
                {
                    using var stream = archive.CreateEntry(entry.Key, CompressionLevel.Optimal).Open();
                    stream.Write(entry.Value, 0, entry.Value.Length);
                }
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(name.Length));
        }

        private void CreateDirectoryLink(string link, string target)
        {
            links.Add(link);
            if (OperatingSystem.IsWindows())
            {
                var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "/d", "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(link, target);
        }
    }
}
