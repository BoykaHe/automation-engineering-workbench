using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.V4.Hmi;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    // Issue #28 sibling: the Classic screen builder writes the culture of a {culture:text} map (neutral zh -> zh-CN) on the text
    // item and the font item, and the optional screen culture for plain text, instead of a forced zh-CN.
    public sealed class ClassicHmiScreenCultureTests
    {
        [Theory]
        [InlineData("{\"en-US\":\"Start\"}", "en-US", "Start")]
        [InlineData("{\"zh\":\"启动\"}", "zh-CN", "启动")]
        [InlineData("{\"de-DE\":\"Start\",\"zh-CN\":\"启动\"}", "zh-CN", "启动")]
        public void A_culture_map_names_the_text_and_font_culture(string text, string culture, string expected)
        {
            foreach (string type in new[] { "Text", "Button" })
            {
                var item = Item(Build("{\"Items\":[{\"Type\":\"" + type + "\",\"Name\":\"Start\",\"Text\":" + text + "}]}"));
                Assert.All(TextCultures(item), actual => Assert.Equal(culture, actual));
                Assert.Equal(culture, FontCulture(item));
                Assert.All(item.Descendants("p"), p => Assert.Equal(expected, p.Value));
            }
        }

        [Fact]
        public void Plain_text_uses_the_screen_culture()
        {
            var document = Build("{\"Screen\":{\"Name\":\"Main\",\"culture\":\"en-US\"},"
                + "\"Items\":[{\"Type\":\"Text\",\"Name\":\"Title\",\"Text\":\"Start\"}]}");
            Assert.DoesNotContain(document.Descendants("Culture"), culture => culture.Value == "zh-CN");
            Assert.All(document.Descendants("Culture"), culture => Assert.Equal("en-US", culture.Value));
        }

        [Fact]
        public void A_map_key_wins_over_the_screen_culture()
        {
            var item = Item(Build("{\"Screen\":{\"Name\":\"Main\",\"culture\":\"en-US\"},"
                + "\"Items\":[{\"Type\":\"Text\",\"Name\":\"T\",\"Text\":{\"de-DE\":\"Start\"}}]}"));
            Assert.Equal(new[] { "de-DE" }, TextCultures(item));
            Assert.Equal("de-DE", FontCulture(item));
        }

        [Fact]
        public void The_v4_screen_spec_carries_the_culture_to_the_builder()
        {
            var spec = JsonSerializer.Deserialize<ClassicScreenSpec>(
                "{\"screen\":{\"name\":\"Main\",\"culture\":\"en-US\"},\"items\":[{\"type\":\"Text\",\"name\":\"Title\",\"text\":\"Start\"}]}")!;
            var document = Build(spec.ToBuilderInput().ToJsonString());
            Assert.All(document.Descendants("Culture"), culture => Assert.Equal("en-US", culture.Value));
        }

        [Fact]
        public void Without_a_screen_culture_the_help_text_takes_the_first_map_culture()
        {
            string Help(string design) => Build(design).Descendants("MultilingualText")
                .Single(text => (string?)text.Attribute("CompositionName") == "HelpText").Descendants("Culture").Single().Value;
            Assert.Equal("en-US", Help("{\"Items\":[{\"Type\":\"Text\",\"Name\":\"A\",\"Text\":\"plain\"},"
                + "{\"Type\":\"Button\",\"Name\":\"B\",\"Text\":{\"en-US\":\"Start\"}}]}"));
            Assert.Equal("de-DE", Help("{\"Screen\":{\"Name\":\"Main\",\"culture\":\"de-DE\"},"
                + "\"Items\":[{\"Type\":\"Text\",\"Name\":\"T\",\"Text\":{\"en-US\":\"Start\"}}]}"));
            Assert.Equal("zh-CN", Help("{\"Items\":[{\"Type\":\"Text\",\"Name\":\"T\",\"Text\":\"plain\"}]}"));
        }

        [Fact]
        public void Without_a_culture_plain_text_keeps_the_previous_form()
        {
            var item = Item(Build("{\"Items\":[{\"Type\":\"Text\",\"Name\":\"Title\",\"Text\":\"Start\"}]}"));
            Assert.Equal(new[] { "zh-CN" }, TextCultures(item));
            Assert.Equal("zh-CN", FontCulture(item));
        }

        private static XDocument Build(string design)
            => XDocument.Parse(ClassicHmiScreenXmlBuilder.BuildFromJson(design)["xml"]!.GetValue<string>());

        private static XElement Item(XDocument document)
            => document.Descendants().Single(e => e.Name.LocalName is "Hmi.Screen.TextField" or "Hmi.Screen.Button");

        private static string[] TextCultures(XElement item)
            => item.Descendants("MultilingualTextItem").Select(text => text.Element("AttributeList")!.Element("Culture")!.Value).ToArray();

        private static string FontCulture(XElement item)
            => item.Descendants("Hmi.Globalization.FontItem").Single().Element("AttributeList")!.Element("Culture")!.Value;
    }
}
