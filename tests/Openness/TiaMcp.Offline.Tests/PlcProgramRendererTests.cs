using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using TiaMcp.Core.Protocol.V4;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Offline.Tests
{
    public sealed class PlcProgramRendererTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "plc-render-" + Guid.NewGuid().ToString("N"));
        public PlcProgramRendererTests() => Directory.CreateDirectory(root);
        private string Put(string name, string text) { string path = Path.Combine(root, name); File.WriteAllText(path, text); return path; }
        private string Output(string name = "page.html") => Path.Combine(root, name);

        // Synthetic namespace variants exercise parsing; they are not per-release native export evidence.
        private static string Block(string name, string language, string network, string version = "V21", int ns = 5)
            => "<Document><Engineering version=\"" + version + "\"/><SW.Blocks.FB ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>42</Number><ProgrammingLanguage>" + language + "</ProgrammingLanguage>"
                + "<Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Input\"><Member Name=\"Enabled\" Datatype=\"Bool\"><StartValue>true</StartValue></Member></Section></Sections></Interface></AttributeList>"
                + "<ObjectList><MultilingualText CompositionName=\"Title\"><ObjectList><MultilingualTextItem><AttributeList><Text>Block title</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText>"
                + "<SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>" + language + "</ProgrammingLanguage><NetworkSource>" + network.Replace("NS", "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v" + ns)
                + "</NetworkSource></AttributeList><ObjectList><MultilingualText CompositionName=\"Comment\"><ObjectList><MultilingualTextItem><AttributeList><Text>Network comment &amp; &lt;script&gt;</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB></Document>";

        private const string Ladder = "<FlgNet xmlns=\"NS\"><Parts><Access Scope=\"LiteralConstant\" UId=\"1\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>FALSE</ConstantValue></Constant></Access>"
            + "<Access Scope=\"LiteralConstant\" UId=\"2\"><Constant><ConstantType>Time</ConstantType><ConstantValue>T#5s</ConstantValue></Constant></Access>"
            + "<Part Name=\"Contact\" UId=\"10\"/><Part Name=\"Contact\" UId=\"11\"/><Call UId=\"12\"><CallInfo Name=\"Timer\" BlockType=\"FB\"><Instance Scope=\"LocalVariable\"><Component Name=\"timer1\"/></Instance><Parameter Name=\"PT\" Section=\"Input\" Type=\"Time\"/></CallInfo></Call><Part Name=\"Coil\" UId=\"13\"/></Parts>"
            + "<Wires><Wire UId=\"20\"><IdentCon UId=\"1\"/><NameCon UId=\"10\" Name=\"operand\"/></Wire><Wire UId=\"21\"><IdentCon UId=\"2\"/><NameCon UId=\"12\" Name=\"PT\"/></Wire>"
            + "<Wire UId=\"22\"><Powerrail/><NameCon UId=\"10\" Name=\"in\"/><NameCon UId=\"11\" Name=\"in\"/></Wire><Wire UId=\"23\"><NameCon UId=\"10\" Name=\"out\"/><NameCon UId=\"11\" Name=\"out\"/><NameCon UId=\"12\" Name=\"en\"/></Wire>"
            + "<Wire UId=\"24\"><NameCon UId=\"12\" Name=\"eno\"/><NameCon UId=\"13\" Name=\"in\"/></Wire></Wires></FlgNet>";

        [Theory]
        [InlineData("14sp1", 1)][InlineData("15.1", 2)][InlineData("16", 3)][InlineData("17", 4)]
        [InlineData("18", 4)][InlineData("19", 4)][InlineData("20", 5)][InlineData("21", 5)]
        public void Shared_renderer_accepts_namespace_variants(string release, int ns)
        {
            string input = Put("block.xml", Block("Main", "LAD", Ladder, "V" + release, ns));
            var result = PlcProgramRenderer.Write(input, Output(), false, release, "test");
            Assert.True(result.Ok, result.Error?.Message);
            Assert.Equal(Execution.Completed, result.Meta.Execution);
            Assert.Equal(BehaviorPolicy.NotApplicable, result.Meta.BehaviorPolicy);
            var html = File.ReadAllText(Output());
            foreach (string expected in new[] { "Block title", "Enabled", "Bool", "true", "Network comment &amp; &lt;script&gt;", ">#timer1</text>", ">PT</text>", ">T#5s</text>", "Finding: constant open contact", "data-uid=\"13\"", "<svg", "Called by" }) Assert.Contains(expected, html);
            Assert.DoesNotContain("wired / unassigned", html);
            Assert.DoesNotContain("operand =", html);
            Assert.DoesNotContain("<script", html);
            Assert.DoesNotContain("src=", html);
            var svg = XElement.Parse(html.Substring(html.IndexOf("<svg", StringComparison.Ordinal)).Split(new[] { "</svg>" }, StringSplitOptions.None)[0] + "</svg>");
            Assert.True(svg.Descendants().Count(e => e.Name.LocalName == "path") >= 4);
            var wire = McpResult.From(result);
            Assert.Equal(V4Json.Serialize(result), wire.Content[0].Text);
            Assert.Equal(release, wire.StructuredContent.GetProperty("meta").GetProperty("releaseKey").GetString());
        }

        [Fact]
        public void Atlas_links_an_FC_selected_by_global_instance_and_renders_it_once()
        {
            const string network = """
                <StructuredText><Access Scope="Call"><CallInfo BlockType="FC">
                <Instance Scope="GlobalVariable"><Component Name="Calculate"/></Instance>
                <Token Text="("/><Token Text=")"/></CallInfo></Access><Token Text=";"/></StructuredText>
                """;
            string exports = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
            File.WriteAllText(Path.Combine(exports, "Caller.xml"), Block("Caller", "SCL", network, "V17"));
            File.WriteAllText(Path.Combine(exports, "Calculate.xml"), Block("Calculate", "SCL", "<StructuredText/>", "V17")
                .Replace("SW.Blocks.FB", "SW.Blocks.FC"));
            var result = PlcProgramRenderer.Write(exports, Output(), true, "17");
            Assert.True(result.Ok, result.Error?.Message);
            string html = System.Net.WebUtility.HtmlDecode(File.ReadAllText(Output()));
            Assert.Contains("\"Calculate\"();", html);
            Assert.Contains("1: <a href=\"#block-2\">Caller</a>", html);
        }

        [Fact]
        public void Atlas_links_calls_and_limits_called_by_to_included_blocks()
        {
            var exports = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
            File.WriteAllText(Path.Combine(exports, "main.xml"), Block("Main", "FBD", Ladder));
            File.WriteAllText(Path.Combine(exports, "timer.xml"), Block("Timer", "SCL", "<StructuredText><Token Text=\"#x := 1;\"/></StructuredText>"));
            var result = PlcProgramRenderer.Write(exports, Output(), true, "21");
            Assert.True(result.Ok, result.Error?.Message);
            string html = File.ReadAllText(Output());
            Assert.Contains("FBD shown as ladder equivalent", html);
            Assert.Contains("<a href=\"#block-2\"><g data-uid=\"12\" class=\"instruction\">", html);
            Assert.Contains("1: <a href=\"#block-1\">Main</a>", html);
            Assert.Contains("<code>#x := 1;</code>", html);
            Assert.Contains("inside this atlas only", html);
        }

        [Fact]
        public void Primer_tokens_dark_scheme_components_and_footer_are_self_contained()
        {
            var input = Put("block.xml", Block("Primer", "LAD", Ladder));
            Assert.True(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            string html = File.ReadAllText(Output());
            foreach (string expected in new[] { ":root{color-scheme:light dark", "--bg:#F6F8FA", "--card:#FFFFFF", "--cardBorder:#D0D7DE", "--accent:#0B7A99",
                "--warnBg:#FFF8C5", "--codeText:var(--text)", "@media(prefers-color-scheme:dark)", "--bg:#0D1117", "--card:#161B22", "--accent:#4FC3E0",
                "--warnBg:rgba(210,153,34,.15)", "'Noto Sans SC'", "'JetBrains Mono'", "padding:26px 36px", "<details class=\"interface\" open>",
                "grid-template-columns:80px 1.2fr 90px 1fr 1.6fr", "grid-template-columns:52px 1.5fr 60px 56px 1.1fr 1fr 1fr 1.3fr",
                "class=\"network-id\">N1", "class=\"inspection-note\"", "aria-label=\"Inspection\">!", "← Back to catalog",
                "Drawn offline from exported SimaticML files — not a TIA Portal screenshot." }) Assert.Contains(expected, html);
            Assert.DoesNotContain("<script", html);
            Assert.DoesNotContain("@import", html);
            Assert.DoesNotContain("url(", html);
            var svg = Svgs(html).Single();
            var marked = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
            Assert.Equal("contact-no has-finding", (string?)marked.Attribute("class"));
            var highlight = marked.Elements().Single(e => (string?)e.Attribute("class") == "finding");
            Assert.Equal("rect", highlight.Name.LocalName);
            Assert.Equal("36", (string?)highlight.Attribute("width"));
            Assert.Equal("40", (string?)highlight.Attribute("height"));
            Assert.Equal("Finding: constant open contact", highlight.Value);
        }

        [Fact]
        public void Every_light_token_has_an_explicit_dark_counterpart_with_the_README_palette()
        {
            string html = RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Catalog/Primer.xml", out _);
            var blocks = Regex.Matches(html, @":root\{([^}]+)\}").Cast<Match>().Select(m =>
                Regex.Matches(m.Groups[1].Value, @"--([\w]+):([^;}]+)").Cast<Match>().ToDictionary(t => t.Groups[1].Value, t => t.Groups[2].Value)).ToArray();
            Assert.Equal(2, blocks.Length);
            Assert.Equal(blocks[0].Keys.OrderBy(k => k), blocks[1].Keys.OrderBy(k => k));
            string palette = "bg=#0D1117;card=#161B22;cardSoft=#0D1117;cardSel=#1A2730;cardBorder=#30363D;divider=#21262D;input=#0D1117;inputBorder=#30363D;"
                + "pill=#21262D;pillHover=#30363D;menuBg=#161B22;text=#E6EDF3;textMuted=#8D96A0;textFaint=#6E7681;checkBorder=#6E7681;accent=#4FC3E0;"
                + "onAccent=#0D1117;primaryBg=#238636;warn=#D29922;warnBg=rgba(210,153,34,.15);ok=#3FB950;okBg=rgba(63,185,80,.15);"
                + "noteBg=rgba(56,139,253,.15);noteBorder=rgba(56,139,253,.4);noteAccent=#58A6FF;codeBg=#0D1117;codeText=var(--text)";
            foreach (string token in palette.Split(';'))
            {
                var pair = token.Split('=');
                Assert.Equal(pair[1], blocks[1][pair[0]]);
            }
            Assert.Equal(blocks[0]["font"], blocks[1]["font"]);
            Assert.Equal(blocks[0]["mono"], blocks[1]["mono"]);
        }

        [Fact]
        public void Catalog_cells_are_single_line_with_short_headers_and_a_filename_tooltip()
        {
            string input = Put("source & name.xml", Block("A long block name", "LAD", Ladder));
            Assert.True(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            string html = File.ReadAllText(Output());
            string table = Regex.Match(html, "<table class=\"catalog\".*?</table>", RegexOptions.Singleline).Value;
            Assert.Contains("min-width:0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis", html);
            Assert.Equal(new[] { "No.", "Name", "Lang.", "Nets", "L / C / E", "Calls", "Called by", "Source file" },
                Regex.Matches(table, "<th>(.*?)</th>").Cast<Match>().Select(m => m.Groups[1].Value));
            Assert.Contains("<td class=\"mono source\" title=\"" + System.Net.WebUtility.HtmlEncode(input) + "\">source &amp; name.xml</td>", table);
            Assert.DoesNotContain("<br>", table);
            Assert.Contains("No.: block type and number. Lang.: programming language. Nets: network count. L / C / E: ladder / code / empty networks.", html);
            Assert.Contains("inside this atlas only; external callers are not counted", html);
        }

        [Fact]
        public void Terminal_coils_and_boolean_box_outputs_reach_the_right_rail_on_a_640_unit_canvas()
        {
            var primer = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Catalog/Primer.xml", out _));
            foreach (var svg in primer)
            {
                Assert.Equal("640", ((string)svg.Attribute("viewBox")!).Split(' ')[2]);
                Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "power-rail" && ((string)e.Attribute("d")!).StartsWith("M 640 16 V ", StringComparison.Ordinal));
                string id = (string)svg.Descendants().Single(e => ((string?)e.Attribute("class"))?.StartsWith("coil", StringComparison.Ordinal) == true).Attribute("data-uid")!;
                var coil = SymbolBounds(svg, id);
                Assert.Equal(616, coil.right);
                Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "wire" && (string?)e.Attribute("d") == $"M {coil.right} {coil.y} H 640");
                Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "wire" && ((string)e.Attribute("d")!).StartsWith($"M {coil.left} {coil.y} H ", StringComparison.Ordinal));
            }
            var boxes = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml", out _));
            foreach (var svg in boxes)
            {
                var node = svg.Descendants().Single(e => e.Attribute("data-uid") != null);
                var box = node.Elements().Single(e => (string?)e.Attribute("class") == "box");
                var flow = node.Elements().FirstOrDefault(e => (string?)e.Attribute("class") == "pin-name" && (e.Value == "Q" || e.Value == "ENO" || e.Value == "QU" || e.Value == "QD"));
                int right = (int)box.Attribute("x")! + (int)box.Attribute("width")!;
                // The box stops 24 units before the rail, or far enough for its longest output label to end 8 units before it.
                int label = node.Descendants()
                    .Where(e => (string?)e.Attribute("class") is "pin-value" or "pin-open" && (string?)e.Attribute("text-anchor") == "start")
                    .Select(e => 7 * (e.HasElements ? e.Elements().Max(t => t.Value.Length) : e.Value.Length)).DefaultIfEmpty(0).Max();
                Assert.Equal(640 - (label == 0 ? 24 : 16 + 5 + label + 8), right);
                if (flow != null)
                {
                    int y = (int)flow.Attribute("y")! - 4;
                    Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "wire" && (string?)e.Attribute("d") == $"M {right} {y} H 640");
                }
                else Assert.DoesNotContain(svg.Elements(), e => (string?)e.Attribute("class") == "wire" && ((string)e.Attribute("d")!).StartsWith($"M {right} ", StringComparison.Ordinal));
                foreach (var pin in node.Elements().Where(e => (string?)e.Attribute("class") == "pin"))
                {
                    var point = ((string)pin.Attribute("d")!).Split(' ');
                    int edge = int.Parse(point[1]), outer = int.Parse(point[4]);
                    Assert.True(edge == (int)box.Attribute("x")! || edge == right);
                    Assert.Equal(16, Math.Abs(edge - outer));
                }
            }
            string open = "<FlgNet xmlns=\"NS\"><Parts><Part UId=\"10\" Name=\"TON\"/></Parts><Wires><Wire><NameCon UId=\"10\" Name=\"IN\"/><OpenCon/></Wire></Wires></FlgNet>";
            Assert.True(PlcProgramRenderer.Write(Put("open.xml", Block("Open", "LAD", open)), Output(), false, "21").Ok);
            var opened = Svgs(File.ReadAllText(Output())).Single();
            var openPin = opened.Elements().Single(e => (string?)e.Attribute("class") == "open-pin");
            var openBox = opened.Descendants().Single(e => (string?)e.Attribute("class") == "box");
            int pinX = (int)openPin.Attribute("cx")!, pinY = (int)openPin.Attribute("cy")!;
            Assert.Equal((int)openBox.Attribute("x")! - 18, pinX);
            Assert.Contains(opened.Elements(), e => (string?)e.Attribute("class") == "wire" && (string?)e.Attribute("d") == $"M {pinX + 18} {pinY} H {pinX}");
        }

        [Fact]
        public void Primer_svg_uses_contact_coil_rail_and_timer_geometry_without_losing_pins()
        {
            string html = RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml", out _);
            var svgs = Svgs(html);
            Assert.All(svgs, svg => Assert.Equal("640", (string?)svg.Attribute("width")));
            Assert.Contains("svg .symbol,svg .power-rail{stroke-width:2}", html);
            var timer = svgs[0].Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
            var box = timer.Elements().Single(e => (string?)e.Attribute("class") == "box");
            Assert.Equal("150", (string?)box.Attribute("width"));
            Assert.Equal("100", (string?)box.Attribute("height"));
            Assert.Equal(new[] { "IN", "PT", "Q", "ET" }, timer.Elements().Where(e => (string?)e.Attribute("class") == "pin-name").Select(e => e.Value));
            Assert.True((int)timer.Elements().Single(e => (string?)e.Attribute("class") == "instance").Attribute("y")! < (int)box.Attribute("y")!);
            foreach (var pin in timer.Elements().Where(e => (string?)e.Attribute("class") == "pin-name"))
                Assert.Equal(pin.Value == "Q" || pin.Value == "ET" ? (int)box.Attribute("x")! + 142 : (int)box.Attribute("x")! + 8, (int)pin.Attribute("x")!);
            var drawing = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/RoutingParts.xml", out _))[0];
            var contact = drawing.Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
            var path = (string)contact.Elements().Single(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!;
            var bars = Regex.Matches(path, @"M (-?\d+) (-?\d+) V (-?\d+)").Cast<Match>().ToArray();
            Assert.Equal(2, bars.Length);
            Assert.All(bars, bar => Assert.Equal(24, int.Parse(bar.Groups[3].Value) - int.Parse(bar.Groups[2].Value)));
            Assert.Equal(16, int.Parse(bars[1].Groups[1].Value) - int.Parse(bars[0].Groups[1].Value));
            var coil = drawing.Descendants().Single(e => (string?)e.Attribute("data-uid") == "17");
            Assert.Equal(4, Regex.Matches((string)coil.Elements().Single(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!, " Q ").Count);
        }

        [Fact]
        public void Catalog_matches_generated_golden_and_preserves_all_export_data()
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "eng/msbuild/Version.props"))) repository = repository.Parent;
            Assert.NotNull(repository);
            var inputs = Directory.GetFiles(Path.Combine(repository!.FullName, "content/templates/mcp-full-e2e-verify/plc/blocks"), "*LAD*.xml")
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Assert.Equal(4, inputs.Length);
            string exports = Directory.CreateDirectory(Path.Combine(root, "catalog")).FullName;
            foreach (string input in inputs) File.Copy(input, Path.Combine(exports, Path.GetFileName(input)));
            Assert.True(PlcProgramRenderer.Write(exports, Output(), true, "21").Ok);
            string html = File.ReadAllText(Output());
            foreach (string input in inputs)
                html = html.Replace(System.Net.WebUtility.HtmlEncode(Path.Combine(exports, Path.GetFileName(input))), "templates/mcp-full-e2e-verify/plc/blocks/" + Path.GetFileName(input));
            Assert.Equal(File.ReadAllText(Path.Combine(repository.FullName, "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Catalog/cookbook.html")), html);
            Assert.Contains("PROGRAM ATLAS", html);
            Assert.Contains("class=\"uncalled\"", html);
            Assert.Contains("class=\"called-by\">0 · Not called", html);
            Assert.Equal(4, Regex.Matches(html, "<article class=\"doc page\"").Count);
        }

        [Fact]
        public void Primer_sample_keeps_mixed_networks_and_matches_generated_golden()
        {
            string relative = "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Catalog/Primer.xml";
            string html = RenderFixture(relative, out string input);
            Assert.Equal(File.ReadAllText(input + ".html"), html.Replace(System.Net.WebUtility.HtmlEncode(input), relative));
            Assert.Equal(3, Svgs(html).Length);
            Assert.Contains("3 / 1 / 1", html);
            Assert.Contains("<code>#Speed_SP := LIMIT(MN := 0, IN := #Speed_SP, MX := 100);</code>", html);
            Assert.Contains("Finding: constant open contact", html);
            Assert.Contains("Empty network.", html);
            var svg = Svgs(html)[0];
            Assert.Equal(2, svg.Elements().Count(e => (string?)e.Attribute("class") == "power-rail"));
            var nc = svg.Descendants().Single(e => (string?)e.Attribute("class") == "contact-nc");
            Assert.Matches(@"^M \d+ \d+ L \d+ \d+$", (string)nc.Elements().Where(e => (string?)e.Attribute("class") == "symbol").Last().Attribute("d")!);
        }

        [Theory]
        [InlineData("LAD", "<FlgNet xmlns=\"NS\"><Parts/><Wires/></FlgNet>")]
        [InlineData("SCL", "<StructuredText/>")]
        [InlineData("STL", "<StructuredText/>")]
        public void Empty_networks_are_explicit(string language, string network)
        {
            var input = Put("block.xml", Block("Empty", language, network));
            Assert.True(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            Assert.Contains("Empty network.", File.ReadAllText(Output()));
            Assert.Contains("0 / 0 / 1", File.ReadAllText(Output()));
        }

        [Fact]
        public async Task Existing_output_and_concurrent_creators_cannot_overwrite()
        {
            string input = Put("block.xml", Block("Empty", "LAD", "<FlgNet xmlns=\"NS\"><Parts/><Wires/></FlgNet>"));
            Put("page.html", "preserve");
            Assert.Equal(ErrorCode.AlreadyExists, PlcProgramRenderer.Write(input, Output(), false, "21").Error!.Code);
            Assert.Equal("preserve", File.ReadAllText(Output()));
            var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() => PlcProgramRenderer.Write(input, Output("race.html"), false, "21"))).ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.Single(results, r => r.Ok);
            Assert.Single(results, r => r.Error?.Code == ErrorCode.AlreadyExists);
        }

        [Fact]
        public void Repository_samples_match_generated_html_goldens()
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "eng/msbuild/Version.props"))) repository = repository.Parent;
            Assert.NotNull(repository);
            var goldenRoot = Path.Combine(repository!.FullName, "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender");
            var fixtures = Directory.GetFiles(goldenRoot, "*.html");
            Assert.Equal(6, fixtures.Length);
            int index = 0;
            foreach (string golden in fixtures)
            {
                string fileName = Path.GetFileName(golden);
                string relative = fileName.StartsWith("templates_plc_", StringComparison.Ordinal)
                    ? "templates/plc/block-xml/" + fileName.Substring("templates_plc_block-xml_".Length)
                    : "templates/mcp-full-e2e-verify/plc/blocks/" + fileName.Substring("templates_mcp-full-e2e-verify_plc_blocks_".Length);
                relative = relative.Substring(0, relative.Length - ".html".Length);
                string input = Path.GetFullPath(Path.Combine(repository.FullName, "content", relative));
                string output = Output("golden-" + index++ + ".html");
                var result = PlcProgramRenderer.Write(input, output, false, "21");
                Assert.True(result.Ok, result.Error?.Message);
                string html = File.ReadAllText(output).Replace(System.Net.WebUtility.HtmlEncode(input), relative);
                Assert.Equal(File.ReadAllText(golden), html);
            }
        }

        [Fact]
        public void Instruction_boxes_and_disconnected_islands_keep_their_actual_names()
        {
            string graph = Ladder.Replace("</Parts>", "<Part Name=\"TON\" UId=\"90\"/><Part Name=\"SCoil\" UId=\"91\"/></Parts>");
            string input = Put("islands.xml", Block("Islands", "FBD", graph));
            Assert.True(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            string html = File.ReadAllText(Output());
            Assert.Contains(">TON</text>", html);
            Assert.Contains(">Timer</text>", html);
            Assert.Contains("data-uid=\"90\"", html);
            Assert.Contains("data-uid=\"91\"", html);
            Assert.Contains("class=\"coil-set\"", html);
        }

        [Fact]
        public void Routing_moves_fractional_coil_arcs_in_both_directions()
        {
            const string arc = "M 42.5 18 Q 40 24 40 30 Q 40 36 42.5 42";
            Assert.Equal("M 52.5 25 Q 50 31 50 37 Q 50 43 52.5 49", PlcProgramRenderer.ShiftPath(arc, 10, 7));
        }

        [Theory]
        [InlineData("Coil", false, "", 18)]
        [InlineData("Coil", true, "", 18)]
        [InlineData("SCoil", false, "S", 18)]
        [InlineData("RCoil", false, "R", 18)]
        [InlineData("PCoil", false, "P", 24)]
        [InlineData("NCoil", false, "N", 24)]
        public void Output_coils_keep_open_arcs_on_the_wire_after_alignment(string name, bool negated, string letter, int halfWidth)
        {
            var part = new XElement("Part", new XAttribute("Name", name), new XAttribute("UId", 10));
            if (negated) part.Add(new XElement("Negated", new XAttribute("Name", "operand")));
            var network = new XElement("FlgNet", new XElement("Parts", part),
                XElement.Parse("<Wires><Wire><Powerrail/><NameCon UId='10' Name='in'/></Wire></Wires>"));
            var svg = PlcProgramRenderer.RenderLadderNetwork(network, new System.Collections.Generic.HashSet<string>());
            var coil = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
            var paths = coil.Elements().Where(e => e.Name.LocalName == "path").ToArray();
            Assert.Equal(negated ? 2 : 1, paths.Length);
            var d = (string)paths[0].Attribute("d")!;
            var leads = Regex.Match(d, @"^M (\d+) (\d+) H (\d+) M (\d+) \2 H (\d+)");
            Assert.True(leads.Success, d);
            int x = int.Parse(leads.Groups[1].Value) + 30, y = int.Parse(leads.Groups[2].Value);
            Assert.Equal(x + 30, int.Parse(leads.Groups[5].Value));
            foreach (var sign in new[] { -1, 1 })
            {
                int join = x + sign * halfWidth;
                decimal end = join - sign * 2.5m;
                Assert.Equal(join, int.Parse(leads.Groups[sign < 0 ? 3 : 4].Value));
                Assert.Contains(FormattableString.Invariant($"M {end} {y - 12} Q {join} {y - 6} {join} {y} Q {join} {y + 6} {end} {y + 12}"), d);
            }
            if (negated) Assert.Equal(FormattableString.Invariant($"M {x - 12.5m} {y + 11} L {x + 12.5m} {y - 11}"), (string?)paths[1].Attribute("d"));
            var mark = coil.Elements().SingleOrDefault(e => (string?)e.Attribute("class") == "symbol-mark");
            Assert.Equal(letter, mark?.Value ?? "");
            if (mark != null)
            {
                Assert.Equal(x, (int)mark.Attribute("x")!);
                Assert.Equal(20.5, (double)mark.Attribute("font-size")!);
            }
        }

        [Theory]
        [InlineData("Contact", false, "contact-no", "")]
        [InlineData("Contact", true, "contact-nc", "")]
        [InlineData("PContact", false, "contact-positive", "P")]
        [InlineData("NContact", false, "contact-negative", "N")]
        [InlineData("Coil", false, "coil", "")]
        [InlineData("Coil", true, "coil-negated", "")]
        [InlineData("SCoil", false, "coil-set", "S")]
        [InlineData("RCoil", false, "coil-reset", "R")]
        public void Ladder_symbols_are_paths_with_the_operand_above_and_no_instruction_box(string name, bool negated, string kind, string mark)
        {
            string graph = "<FlgNet xmlns=\"NS\"><Parts><Access Scope=\"LocalVariable\" UId=\"1\"><Symbol><Component Name=\"Ready\"/></Symbol></Access><Part Name=\"" + name
                + "\" UId=\"10\">" + (negated ? "<Negated Name=\"operand\"/>" : "") + "</Part></Parts><Wires><Wire><IdentCon UId=\"1\"/><NameCon UId=\"10\" Name=\"operand\"/></Wire><Wire><Powerrail/><NameCon UId=\"10\" Name=\"in\"/></Wire></Wires></FlgNet>";
            Assert.True(PlcProgramRenderer.Write(Put("symbol.xml", Block("Symbol", "LAD", graph)), Output(), false, "21").Ok);
            string html = File.ReadAllText(Output());
            var svg = XElement.Parse(html.Substring(html.IndexOf("<svg", StringComparison.Ordinal)).Split(new[] { "</svg>" }, StringSplitOptions.None)[0] + "</svg>");
            var symbol = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
            Assert.Equal(kind, (string?)symbol.Attribute("class"));
            Assert.DoesNotContain(symbol.Descendants(), e => e.Name.LocalName == "rect");
            Assert.Contains(symbol.Elements(), e => e.Name.LocalName == "path" && (string?)e.Attribute("class") == "symbol");
            var operand = symbol.Elements().Single(e => (string?)e.Attribute("class") == "operand");
            Assert.Equal("#Ready", operand.Value);
            int rungY = int.Parse(((string)symbol.Elements().First(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!).Split(' ')[2]);
            Assert.True((int)operand.Attribute("y")! < rungY - 15);
            Assert.DoesNotContain(symbol.Elements(), e => (string?)e.Attribute("class") == "pin-name");
            if (mark.Length > 0) Assert.Equal(mark, symbol.Elements().Single(e => (string?)e.Attribute("class") == "symbol-mark").Value);
            Assert.Contains(".diagram svg{display:block;width:640px;max-width:100%;height:auto;overflow:visible}", html);
            Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "power-rail");
        }

        [Fact]
        public void Box_parameters_are_outside_the_matching_pin_and_parallel_branches_are_vertical()
        {
            string graph = Ladder.Replace("</Parts>", "<Access Scope=\"LocalVariable\" UId=\"3\"><Symbol><Component Name=\"Elapsed\"/></Symbol></Access></Parts>")
                .Replace("</CallInfo>", "<Parameter Name=\"ET\" Section=\"Output\" Type=\"Time\"/></CallInfo>")
                .Replace("</Wires>", "<Wire><IdentCon UId=\"3\"/><NameCon UId=\"12\" Name=\"ET\"/></Wire></Wires>");
            Assert.True(PlcProgramRenderer.Write(Put("pins.xml", Block("Pins", "LAD", graph)), Output(), false, "21").Ok);
            string html = File.ReadAllText(Output());
            var svg = XElement.Parse(html.Substring(html.IndexOf("<svg", StringComparison.Ordinal)).Split(new[] { "</svg>" }, StringSplitOptions.None)[0] + "</svg>");
            var box = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "12");
            var rect = box.Elements().Single(e => e.Name.LocalName == "rect");
            var pt = box.Elements().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == "PT");
            var value = box.Elements().Single(e => (string?)e.Attribute("class") == "pin-value" && e.Value == "T#5s");
            Assert.True((int)value.Attribute("x")! < (int)rect.Attribute("x")!);
            Assert.True((int)pt.Attribute("x")! > (int)rect.Attribute("x")!);
            Assert.Equal((int)pt.Attribute("y")!, (int)value.Attribute("y")!);
            var et = box.Elements().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == "ET");
            var elapsed = box.Elements().Single(e => (string?)e.Attribute("class") == "pin-value" && e.Value == "#Elapsed");
            int right = (int)rect.Attribute("x")! + (int)rect.Attribute("width")!;
            Assert.True((int)elapsed.Attribute("x")! > right);
            Assert.True((int)et.Attribute("x")! < right);
            Assert.Equal((int)et.Attribute("y")!, (int)elapsed.Attribute("y")!);
            var instance = box.Elements().Single(e => (string?)e.Attribute("class") == "instance");
            Assert.True((int)instance.Attribute("y")! < (int)rect.Attribute("y")!);
            Assert.Contains(box.Elements(), e => e.Value == "EN" && (string?)e.Attribute("class") == "pin-name");
            Assert.Contains(box.Elements(), e => e.Value == "ENO" && (string?)e.Attribute("class") == "pin-name");
            Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "branch" && ((string?)e.Attribute("d"))!.Contains(" V "));
        }

        [Theory]
        [InlineData("EdgeParts")][InlineData("BoxParts")][InlineData("RoutingParts")][InlineData("BranchShapes")]
        public void Synthetic_part_fixtures_match_complete_html_goldens(string name)
        {
            string relative = "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/" + name + ".xml";
            string html = RenderFixture(relative, out string input);
            Assert.Equal(File.ReadAllText(input + ".html"), html.Replace(System.Net.WebUtility.HtmlEncode(input), relative));
            Assert.DoesNotContain(">pre</text>", html);
            Assert.DoesNotContain(">PRE</text>", html);
        }

        [Fact]
        public void Edge_parts_keep_memory_below_the_symbol_or_trigger_box()
        {
            string html = RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/EdgeParts.xml", out _);
            var svgs = Svgs(html);
            string[] names = { "PContact", "NContact", "PCoil", "NCoil", "PBox", "NBox" };
            Assert.Equal(names.Length, svgs.Length);
            for (int i = 0; i < names.Length; i++)
            {
                var node = svgs[i].Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
                var memory = node.Elements().Single(e => (string?)e.Attribute("class") == "edge-memory");
                Assert.Equal("#" + names[i] + "Memory", memory.Value);
                if (i < 4)
                {
                    Assert.DoesNotContain(node.Elements(), e => e.Name.LocalName == "rect");
                    Assert.Equal(i % 2 == 0 ? "P" : "N", node.Elements().Single(e => (string?)e.Attribute("class") == "symbol-mark").Value);
                    var operand = node.Elements().Single(e => (string?)e.Attribute("class") == "operand");
                    Assert.Equal("#" + names[i] + "Signal", operand.Value);
                    Assert.True((int)memory.Attribute("y")! > (int)operand.Attribute("y")!);
                }
                else
                {
                    Assert.Equal(i == 4 ? "P_TRIG" : "N_TRIG", node.Elements().Single(e => (string?)e.Attribute("class") == "instruction-name").Value);
                    Assert.Equal(new[] { "CLK", "Q" }, node.Elements().Where(e => (string?)e.Attribute("class") == "pin-name").Select(e => e.Value));
                    var box = node.Elements().Single(e => e.Name.LocalName == "rect");
                    Assert.True((int)memory.Attribute("y")! > (int)box.Attribute("y")! + (int)box.Attribute("height")!);
                }
            }
        }

        [Fact]
        public void Routing_parts_join_branches_without_boxes_and_pre_enters_the_visible_boolean_pin()
        {
            var svgs = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/RoutingParts.xml", out _));
            Assert.Equal(new[] { "10", "11", "12", "17" }, svgs[0].Descendants().Where(e => e.Attribute("data-uid") != null).Select(e => (string)e.Attribute("data-uid")!));
            Assert.DoesNotContain(svgs[0].Descendants(), e => e.Name.LocalName == "rect");
            AssertParallelGeometry(svgs[0]);
            for (int i = 1; i < svgs.Length; i++)
            {
                var node = svgs[i].Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
                var inputPin = node.Elements().Where(e => (string?)e.Attribute("class") == "pin").ElementAt(i == 3 ? 1 : 0);
                int rungY = int.Parse(((string)inputPin.Attribute("d")!).Split(' ')[2]);
                Assert.Contains(svgs[i].Elements(), e => (string?)e.Attribute("class") == "wire" && ((string?)e.Attribute("d"))!.Contains(" " + rungY + " H 24"));
                Assert.DoesNotContain(node.Elements(), e => e.Value == "pre" || e.Value == "PRE");
                if (i == 1) Assert.Contains(node.Elements(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == "EN");
                else if (i == 2) Assert.Contains(node.Elements(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == "IN" && (int)e.Attribute("y")! == rungY + 4);
                else Assert.DoesNotContain(node.Elements(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == "Start");
                if (i == 3) Assert.Contains(node.Elements(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == "IN");
            }
        }

        [Theory]
        [InlineData("TON", "IN")][InlineData("TOF", "IN")][InlineData("TP", "IN")][InlineData("TONR", "IN")]
        [InlineData("CTU", "CU")][InlineData("CTUD", "CU")][InlineData("CTD", "CD")]
        [InlineData("PBox", "CLK")][InlineData("NBox", "CLK")]
        public void Internal_pre_keeps_the_known_boolean_pin_name(string name, string label)
        {
            string network = "<FlgNet xmlns=\"NS\"><Parts><Part UId=\"10\" Name=\"" + name + "\"/></Parts><Wires><Wire UId=\"20\"><Powerrail/><NameCon UId=\"10\" Name=\"pre\"/></Wire></Wires></FlgNet>";
            Assert.True(PlcProgramRenderer.Write(Put("pre.xml", Block("Pre", "LAD", network)), Output(), false, "21").Ok);
            var svg = Svgs(File.ReadAllText(Output())).Single();
            var pin = svg.Descendants().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == label);
            int y = (int)pin.Attribute("y")! - 4;
            Assert.Contains(svg.Elements(), e => (string?)e.Attribute("class") == "wire" && ((string?)e.Attribute("d"))!.Contains(" " + y + " H 24"));
            Assert.DoesNotContain(svg.Descendants(), e => (string?)e.Attribute("class") == "pin-name" && e.Value.Equals("pre", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Routing_layout_retains_nested_groups_and_ignores_routing_part_order_and_names()
        {
            var svgs = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BranchShapes.xml", out _));
            var a = SymbolBounds(svgs[0], "10"); var b = SymbolBounds(svgs[0], "11"); var c = SymbolBounds(svgs[0], "12");
            var d = SymbolBounds(svgs[0], "14"); var e = SymbolBounds(svgs[0], "15"); var coil = SymbolBounds(svgs[0], "17");
            Assert.Equal(a.left, e.left);
            Assert.Equal(b.left, c.left);
            Assert.True(a.right < b.left && b.right < d.left && d.right < coil.left);
            Assert.Equal(a.y, b.y); Assert.Equal(a.y, d.y); Assert.Equal(a.y, coil.y);
            Assert.True(c.y > b.y && e.y > c.y);
            var joins = VerticalBranches(svgs[0]);
            Assert.Contains(joins, j => j.x > Math.Max(b.right, c.right) && j.x < d.left && j.top == b.y && j.bottom == c.y);
            Assert.Contains(joins, j => j.x > Math.Max(d.right, e.right) && j.x < coil.left && j.top == d.y && j.bottom == e.y);
            var symbols = new[] { a, b, c, d, e, coil };
            Assert.All(joins, j => Assert.DoesNotContain(symbols, s => j.x >= s.left && j.x <= s.right && j.top <= s.y && j.bottom >= s.y));
            AssertParallelGeometry(svgs[1]);
            Assert.Equal(4, svgs[1].Descendants().Count(n => n.Attribute("data-uid") != null));
        }

        private static void AssertParallelGeometry(XElement svg)
        {
            var branches = new[] { "10", "11", "12" }.Select(id => SymbolBounds(svg, id)).ToArray();
            var coil = SymbolBounds(svg, "17");
            Assert.All(branches, p => Assert.Equal(branches[0].left, p.left));
            Assert.True(branches[0].y < branches[1].y && branches[1].y < branches[2].y);
            Assert.Equal(branches[0].y, coil.y);
            Assert.True(coil.left > branches.Max(p => p.right));
            var join = Assert.Single(VerticalBranches(svg), j => j.x > 24);
            Assert.True(join.x > branches.Max(p => p.right) && join.x < coil.left);
            Assert.Equal(branches[0].y, join.top); Assert.Equal(branches[2].y, join.bottom);
            foreach (var branch in branches)
            {
                Assert.Contains(svg.Elements(), n => (string?)n.Attribute("class") == "wire" && (string?)n.Attribute("d") == $"M {branch.left} {branch.y} H 24");
                Assert.Contains(svg.Elements(), n => (string?)n.Attribute("class") == "wire" && (string?)n.Attribute("d") == $"M {branch.right} {branch.y} H {join.x}");
            }
            Assert.Contains(svg.Elements(), n => (string?)n.Attribute("class") == "wire" && (string?)n.Attribute("d") == $"M {coil.left} {coil.y} H {join.x}");
        }

        private static (int left, int right, int y) SymbolBounds(XElement svg, string id)
        {
            var symbol = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == id);
            string path = (string)symbol.Elements().First(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!;
            var leads = Regex.Matches(path, @"M (-?\d+) (-?\d+) H (-?\d+)").Cast<Match>().ToArray();
            Assert.Equal(2, leads.Length);
            var xs = leads.SelectMany(m => new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[3].Value) }).ToArray();
            return (xs.Min(), xs.Max(), int.Parse(leads[0].Groups[2].Value));
        }

        private static (int x, int top, int bottom)[] VerticalBranches(XElement svg)
            => svg.Elements().Where(e => (string?)e.Attribute("class") == "branch")
                .Select(e => Regex.Match((string)e.Attribute("d")!, @"^M (-?\d+) (-?\d+) V (-?\d+)$"))
                .Select(m => (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))).ToArray();

        // Baseline for the ladder rendering plan: the four review samples keep their canvas sizes, every wire end belongs
        // to a rail, a branch, a symbol lead, a pin or another wire, labels stay on the canvas and branches are wired at both ends.
        [Theory]
        [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_LAD.xml")]
        [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BranchShapes.xml")]
        [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml")]
        [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml")]
        public void Review_samples_keep_endpoint_owners_label_bounds_and_branch_connections(string relative)
        {
            var svgs = Svgs(RenderFixture(relative, out _));
            Assert.NotEmpty(svgs);
            foreach (var svg in svgs)
            {
                var view = ((string)svg.Attribute("viewBox")!).Split(' ').Select(int.Parse).ToArray();
                (int x, int top, int bottom)[] Vertical(string kind) => svg.Elements().Where(e => (string?)e.Attribute("class") == kind)
                    .Select(e => Regex.Match((string)e.Attribute("d")!, @"^M (-?\d+) (-?\d+) V (-?\d+)$"))
                    .Select(m => (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))).ToArray();
                var rails = Vertical("power-rail");
                var branches = VerticalBranches(svg);
                Assert.Equal(branches.Length, Vertical("branch").Length);
                var wires = svg.Elements().Where(e => (string?)e.Attribute("class") == "wire")
                    .Select(e => Regex.Match((string)e.Attribute("d")!, @"^M (-?\d+) (-?\d+) H (-?\d+)$"))
                    .Select(m =>
                    {
                        Assert.True(m.Success);
                        return (from: int.Parse(m.Groups[1].Value), y: int.Parse(m.Groups[2].Value), to: int.Parse(m.Groups[3].Value));
                    })
                    .ToArray();
                var leads = svg.Descendants().Where(e => (string?)e.Attribute("class") is "symbol" or "pin")
                    .SelectMany(e => Regex.Matches((string)e.Attribute("d")!, @"M (-?\d+) (-?\d+) H (-?\d+)").Cast<Match>())
                    .SelectMany(m => new[] { (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)),
                        (int.Parse(m.Groups[3].Value), int.Parse(m.Groups[2].Value)) })
                    .Concat(svg.Elements().Where(e => (string?)e.Attribute("class") == "open-pin")
                        .Select(e => ((int)e.Attribute("cx")!, (int)e.Attribute("cy")!)))
                    .ToHashSet();
                var ends = wires.SelectMany(w => new[] { (w.from, w.y), (w.to, w.y) }).ToArray();
                foreach (var end in ends)
                    Assert.True(leads.Contains(end) || ends.Count(other => other == end) > 1
                        || rails.Concat(branches).Any(line => line.x == end.Item1 && line.top <= end.Item2 && end.Item2 <= line.bottom),
                        $"{relative}: loose wire end {end}");
                foreach (var branch in branches)
                    foreach (int y in new[] { branch.top, branch.bottom })
                        Assert.True(ends.Contains((branch.x, y)) || rails.Any(rail => rail.x == branch.x), $"{relative}: open branch end {branch.x},{y}");
                foreach (var text in svg.Descendants().Where(e => e.Name.LocalName == "text"))
                {
                    int x = (int)text.Attribute("x")!, y = (int)text.Attribute("y")!;
                    int width = 7 * (text.HasElements ? text.Elements().Max(t => t.Value.Length) : text.Value.Length);
                    int left = (string?)text.Attribute("text-anchor") switch { "end" => x - width, "middle" => x - width / 2, _ => x };
                    Assert.InRange(left, 0, view[2] - width);
                    Assert.InRange(y, 0, view[3]);
                }
            }
            switch (Path.GetFileNameWithoutExtension(relative))
            {
                case "MCPVerify_FC_LAD":
                    Assert.Equal(new[] { "0 0 640 138", "0 0 640 242" }, svgs.Take(2).Select(svg => (string)svg.Attribute("viewBox")!));
                    break;
                case "BranchShapes":
                    Assert.All(svgs, svg => Assert.Equal("0 0 640 346", (string)svg.Attribute("viewBox")));
                    Assert.Equal(new[] { 64, 168, 272 }, new[] { "10", "12", "15" }.Select(id => SymbolBounds(svgs[0], id).y));
                    break;
                case "BoxParts":
                    // The labels end inside the rail, so every canvas keeps the compact width.
                    Assert.Equal("0 0 640 232", (string)svgs[9].Attribute("viewBox"));
                    Assert.Contains(svgs[9].Elements(), e => (string?)e.Attribute("class") == "power-rail" && (string?)e.Attribute("d") == "M 640 16 V 216");
                    Assert.Equal(640, svgs.Max(svg => int.Parse(((string)svg.Attribute("viewBox")!).Split(' ')[2])));
                    break;
            }
        }

        [Fact]
        public void Boxes_keep_types_parameters_instances_and_unknown_part_notes()
        {
            string html = RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml", out _);
            var svgs = Svgs(html);
            Assert.Equal(12, svgs.Length);
            Assert.Contains("FBD shown as ladder equivalent", html);
            Assert.Contains("Unknown parts shown as labelled boxes: VendorMystery.", html);
            Assert.DoesNotContain("class=\"open-pin\"", html);
            for (int i = 0; i < 7; i++)
            {
                var texts = svgs[i].Descendants().Where(e => e.Name.LocalName == "text").ToArray();
                Assert.Contains(texts, e => (string?)e.Attribute("class") == "instance" && e.Value.EndsWith("Instance", StringComparison.Ordinal));
                Assert.Equal(i < 4 ? "Time" : "Int", texts.Single(e => (string?)e.Attribute("class") == "instruction-type").Value);
                Assert.Contains(texts, e => (string?)e.Attribute("class") == "pin-open" && e.Value == "×");
            }
            for (int i = 7; i < 9; i++)
            {
                Assert.Contains(svgs[i].Descendants(), e => (string?)e.Attribute("class") == "instruction-name" && e.Value == (i == 7 ? "MixedCaseFB" : "MixedCaseFC"));
                Assert.Equal(i == 7 ? 1 : 0, svgs[i].Descendants().Count(e => (string?)e.Attribute("class") == "instance"));
                Assert.Contains(svgs[i].Descendants(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == "Result");
                Assert.Contains(svgs[i].Descendants(), e => (string?)e.Attribute("class") == "pin-value" && e.Value.EndsWith("Result", StringComparison.Ordinal));
            }
            var movePins = svgs[9].Descendants().Where(e => (string?)e.Attribute("class") == "pin-name").Select(e => e.Value).ToArray();
            Assert.Equal(new[] { "EN", "ENO", "IN", "OUT1", "OUT2", "OUT3" }, movePins);
            Assert.DoesNotContain(svgs[9].Descendants(), e => (string?)e.Attribute("class") == "instruction-type");
            Assert.Contains(svgs[10].Descendants(), e => (string?)e.Attribute("class") == "instruction-name" && e.Value == "AND");
            Assert.Contains(svgs[10].Descendants(), e => e.Value == "IN3");
            Assert.Contains(svgs[11].Descendants(), e => (string?)e.Attribute("class") == "instruction-name" && e.Value == "VendorMystery");
        }

        [Fact]
        public void Cookbook_comparisons_not_and_math_use_their_ladder_presentation()
        {
            var drawings = new[] { "MCPVerify_FB_LAD_v3", "MCPVerify_FC_LAD", "MCPVerify_FC_LAD_v2" }
                .SelectMany(n => Svgs(RenderFixture("content/templates/mcp-full-e2e-verify/plc/blocks/" + n + ".xml", out _))).ToArray();
            var comparisons = drawings.SelectMany(s => s.Descendants().Where(e => (string?)e.Attribute("class") == "compare")).ToArray();
            Assert.Equal(new[] { "<", ">", "==", "<>", "<=", ">=" }, comparisons.Select(n => n.Elements().Single(e => (string?)e.Attribute("class") == "symbol-mark").Value));
            foreach (var node in comparisons)
            {
                Assert.DoesNotContain(node.Elements(), e => e.Name.LocalName == "rect" || (string?)e.Attribute("class") == "pin-name");
                var upper = node.Elements().Single(e => (string?)e.Attribute("class") == "operand");
                var lower = node.Elements().Single(e => (string?)e.Attribute("class") == "compare-operand");
                var type = node.Elements().Single(e => (string?)e.Attribute("class") == "instruction-type");
                Assert.Equal("Int", type.Value);
                Assert.True((int)upper.Attribute("y")! < (int)type.Attribute("y")! && (int)type.Attribute("y")! < (int)lower.Attribute("y")!);
            }
            var not = drawings.SelectMany(s => s.Descendants()).Single(e => (string?)e.Attribute("class") == "not");
            Assert.DoesNotContain(not.Elements(), e => e.Name.LocalName == "rect");
            Assert.Contains(not.Elements(), e => (string?)e.Attribute("class") == "symbol-mark" && e.Value == "NOT");
            var boxes = drawings.SelectMany(s => s.Descendants()).Where(e => (string?)e.Attribute("class") == "instruction").ToArray();
            foreach (string name in new[] { "MOVE", "ADD", "SUB", "MUL", "DIV", "MOD" })
            {
                var box = boxes.Single(n => n.Elements().Any(e => (string?)e.Attribute("class") == "instruction-name" && e.Value == name));
                Assert.Contains(box.Elements(), e => e.Value == "EN");
                Assert.Contains(box.Elements(), e => e.Value == "ENO");
                Assert.DoesNotContain(box.Elements(), e => (string?)e.Attribute("class") == "instruction-type" && e.Value != "Int");
            }
        }

        private string RenderFixture(string relative, out string input)
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "eng/msbuild/Version.props"))) repository = repository.Parent;
            Assert.NotNull(repository);
            input = Path.GetFullPath(Path.Combine(repository!.FullName, relative));
            string output = Output(Guid.NewGuid().ToString("N") + ".html");
            var result = PlcProgramRenderer.Write(input, output, false, "21");
            Assert.True(result.Ok, result.Error?.Message);
            return File.ReadAllText(output);
        }

        private static XElement[] Svgs(string html)
            => Regex.Matches(html, "<svg\\b.*?</svg>", RegexOptions.Singleline).Cast<Match>().Select(m => XElement.Parse(m.Value)).ToArray();

        [Fact]
        public void Serial_receive_branches_keep_the_gate_output_pins_and_array_labels()
        {
            string html = RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml", out string input);
            var drawings = Svgs(html);
            var networks = XDocument.Load(input).Descendants().Where(e => e.Name.LocalName == "FlgNet").ToArray();
            for (int i = 0; i < drawings.Length; i++)
            {
                var unknown = new System.Collections.Generic.HashSet<string>();
                var svg = PlcProgramRenderer.RenderLadderNetwork(networks[i], unknown);
                Assert.True(XNode.DeepEquals(drawings[i], svg));
                Assert.Empty(unknown);
            }
            XElement Node(XElement network, string id) => network.Descendants().Single(e => (string?)e.Attribute("data-uid") == id);
            XElement Label(XElement node, string kind, string value) => node.Elements().Single(e => (string?)e.Attribute("class") == kind && e.Value == value);
            static (int left, int right, int enY) Bounds(XElement node)
            {
                var box = node.Elements().Single(e => (string?)e.Attribute("class") == "box");
                int left = (int)box.Attribute("x")!;
                var en = node.Elements().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == "EN");
                return (left, left + (int)box.Attribute("width")!, (int)en.Attribute("y")! - 4);
            }

            var receive = Node(drawings[0], "10");
            Assert.Contains(receive.Elements(), e => (string?)e.Attribute("class") == "instance" && e.Value == "#Receiver");
            foreach (string pin in new[] { "EN_R", "PORT", "BUFFER" })
                Assert.Equal("start", (string?)Label(receive, "pin-name", pin).Attribute("text-anchor"));
            foreach (string pin in new[] { "NDR", "ERROR", "STATUS", "LENGTH" })
                Assert.Equal("end", (string?)Label(receive, "pin-name", pin).Attribute("text-anchor"));

            var graph = drawings[1];
            Assert.Equal(8, graph.Descendants().Count(e => e.Attribute("data-uid") != null));
            var fill = Node(graph, "11"); var copy = Node(graph, "12"); var move = Node(graph, "14");
            var middle = Node(graph, "15"); var clear = Node(graph, "16"); var convert = Node(graph, "17");
            var gate = SymbolBounds(graph, "13"); var compare = SymbolBounds(graph, "10");
            Assert.True(Bounds(copy).right < gate.left && gate.right < Bounds(move).left);
            var bus = Assert.Single(VerticalBranches(graph));
            void Connected(int x, int y, int to) => Assert.Contains(graph.Elements(), e => (string?)e.Attribute("class") == "wire"
                && (string?)e.Attribute("d") == $"M {x} {y} H {to}");
            Connected(compare.right, compare.y, bus.x);
            foreach (var entry in new[] { fill, middle, convert }) Connected(Bounds(entry).left, Bounds(entry).enY, bus.x);
            Assert.Equal(compare.y, bus.top);
            Assert.Equal(Bounds(convert).enY, bus.bottom);
            foreach (var edge in new[] { (Bounds(fill).right, Bounds(copy).left, gate.y), (Bounds(copy).right, gate.left, gate.y),
                (gate.right, Bounds(move).left, gate.y), (Bounds(middle).right, Bounds(clear).left, Bounds(clear).enY) })
            {
                int bend = (edge.Item1 + edge.Item2) / 2;
                Connected(edge.Item1, edge.Item3, bend); Connected(edge.Item2, edge.Item3, bend);
            }
            Assert.Equal("end", (string?)Label(convert, "pin-name", "Strg").Attribute("text-anchor"));
            Assert.True((int)Label(convert, "pin-value", "#Text").Attribute("x")! > Bounds(convert).right);
            Assert.Equal("start", (string?)Label(convert, "pin-name", "Chars").Attribute("text-anchor"));
            var output = Label(fill, "pin-value", "#StorageAreaForIncomingCharacters[0]");
            var source = Label(copy, "pin-value", "#SerialReceiveBufferCharacters[3]");
            int LongestLine(XElement e) => e.HasElements ? e.Elements().Max(t => t.Value.Length) : e.Value.Length;
            Assert.True((int)output.Attribute("x")! + 7 * LongestLine(output) < (int)source.Attribute("x")! - 7 * LongestLine(source));
        }

        [Fact]
        public void Serial_receive_boxes_show_the_declared_pin_names_and_the_conversion_destination_type()
        {
            var drawings = Svgs(RenderFixture("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml", out _));
            string[] Texts(XElement network, string id, string kind) => network.Descendants()
                .Single(e => (string?)e.Attribute("data-uid") == id).Elements()
                .Where(e => (string?)e.Attribute("class") == kind).Select(e => e.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();
            string[] Sorted(params string[] values) => values.OrderBy(v => v, StringComparer.Ordinal).ToArray();

            Assert.Equal(Sorted("EN", "ENO", "EN_R", "PORT", "BUFFER", "NDR", "ERROR", "STATUS", "LENGTH"), Texts(drawings[0], "10", "pin-name"));
            Assert.Equal(Sorted("EN", "ENO", "Chars", "pChars", "Cnt", "Strg"), Texts(drawings[1], "17", "pin-name"));
            Assert.Equal(new[] { "String" }, Texts(drawings[1], "17", "instruction-type"));
            Assert.Equal(Sorted("EN", "ENO", "IN", "COUNT", "OUT"), Texts(drawings[1], "11", "pin-name"));
            Assert.Equal(Sorted("EN", "ENO", "IN", "OUT1"), Texts(drawings[1], "14", "pin-name"));
            Assert.Equal(new[] { "UInt" }, Texts(drawings[1], "10", "instruction-type"));
        }

        [Fact]
        public void Mixed_case_vendor_flow_output_continues_to_the_rail_like_an_upper_case_one()
        {
            string[] Wires(string eno)
            {
                string flg = $"""
                    <FlgNet><Parts><Part Name="VendorLatch" UId="1"><Parameter Name="Set" Section="Input" Type="Bool"/>
                    <Parameter Name="{eno}" Section="Output" Type="Bool"/></Part></Parts><Wires>
                    <Wire><Powerrail/><NameCon UId="1" Name="Set"/></Wire></Wires></FlgNet>
                    """;
                var svg = PlcProgramRenderer.RenderLadderNetwork(XElement.Parse(flg), new System.Collections.Generic.HashSet<string>());
                Assert.Contains(svg.Descendants(), e => (string?)e.Attribute("class") == "pin-name" && e.Value == eno);
                return svg.Elements().Where(e => (string?)e.Attribute("class") == "wire").Select(e => (string)e.Attribute("d")!).ToArray();
            }
            var upper = Wires("ENO");
            Assert.Contains(upper, d => d.EndsWith(" H 640", StringComparison.Ordinal) && !d.StartsWith("M 24 ", StringComparison.Ordinal));
            Assert.Equal(upper, Wires("Eno"));
        }

        [Fact]
        public void Unknown_instruction_between_contacts_stays_visible_and_explicitly_open_ENO_is_preserved()
        {
            const string flg = """
                <FlgNet><Parts><Part Name="Contact" UId="1"/><Part Name="VendorPredicate" UId="2"/>
                <Part Name="Chars_TO_Strg" UId="3"/></Parts><Wires>
                <Wire><Powerrail/><NameCon UId="1" Name="in"/></Wire>
                <Wire><NameCon UId="1" Name="out"/><NameCon UId="2" Name="in"/></Wire>
                <Wire><NameCon UId="2" Name="out"/><NameCon UId="3" Name="en"/></Wire>
                <Wire><NameCon UId="3" Name="eno"/><OpenCon UId="5"/></Wire></Wires></FlgNet>
                """;
            var unknown = new System.Collections.Generic.HashSet<string>();
            var svg = PlcProgramRenderer.RenderLadderNetwork(XElement.Parse(flg), unknown);
            Assert.Contains("VendorPredicate", unknown);
            Assert.Contains(svg.Descendants(), e => (string?)e.Attribute("class") == "instruction-name" && e.Value == "VendorPredicate");
            var conversion = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "3");
            var box = conversion.Elements().Single(e => (string?)e.Attribute("class") == "box");
            int right = (int)box.Attribute("x")! + (int)box.Attribute("width")!;
            var eno = conversion.Elements().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == "ENO");
            int y = (int)eno.Attribute("y")! - 4;
            var open = svg.Elements().Single(e => (string?)e.Attribute("class") == "open-pin");
            Assert.Equal(right + 18, (int)open.Attribute("cx")!);
            Assert.Equal(y, (int)open.Attribute("cy")!);
            var wires = svg.Elements().Where(e => (string?)e.Attribute("class") == "wire").Select(e => (string)e.Attribute("d")!).ToArray();
            Assert.Equal(new[] { $"M {right} {y} H {right + 18}" }, wires.Where(path => path.StartsWith($"M {right} {y} H ", StringComparison.Ordinal)));
        }

        [Fact]
        public void Invalid_paths_xml_and_multi_block_input_do_not_create_output()
        {
            Assert.Equal(ErrorCode.InvalidArgument, PlcProgramRenderer.Write("relative.xml", Output(), false, "21").Error!.Code);
            Assert.Equal(ErrorCode.NotFound, PlcProgramRenderer.Write(Output("missing.xml"), Output(), false, "21").Error!.Code);
            string input = Put("bad.xml", "<!DOCTYPE Document [<!ENTITY x SYSTEM 'file:///missing'>]><Document>&x;</Document>");
            Assert.False(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            Assert.False(File.Exists(Output()));
            input = Put("two.xml", "<Document><SW.Blocks.FC/><SW.Blocks.FB/></Document>");
            Assert.False(PlcProgramRenderer.Write(input, Output(), false, "21").Ok);
            Assert.False(File.Exists(Output()));
        }

        public void Dispose()
        {
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root));
            Directory.Delete(root, true);
        }
    }
}
