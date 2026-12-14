using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Shared;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    // An approved online write shows every value in full: a value the card would show only as its byte length and sha256 is refused.
    public sealed class OnlineWriteValueCardTests
    {
        [Fact]
        public void Web_write_value_longer_than_the_card_shows_is_refused()
        {
            Assert.Equal(("writes", PendingApproval.OnlineWriteLongValueMessage),
                PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", Writes(new string('x', 4097))));
            var args = Writes(new string('x', 4096));
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            Assert.Equal(new string('x', 4096), (string?)Card("WritePlcWebVars", args)["writes"]![0]!["value"]);
        }

        [Fact]
        public void Open_pipe_value_under_a_text_name_is_refused()
        {
            // WriteTag tags admit only name and value; a free-form message admits any params member.
            var args = new JsonObject { ["confirmWrite"] = true, ["dryRun"] = false, ["request"] = new JsonObject { ["message"] = "SetAlarmState",
                ["params"] = new JsonObject { ["tags"] = new JsonArray(new JsonObject { ["name"] = "Alarm_1", ["value"] = 1, ["AlarmText"] = "x" }) } } };
            Assert.Equal(("request", PendingApproval.OnlineWriteLongValueMessage), PendingApproval.OnlineWriteDisplayRefusal("InvokeUnifiedOpenPipe", args));
        }

        [Fact]
        public void Other_cards_keep_the_summary_of_a_long_value()
        {
            var args = new JsonObject { ["rows"] = new JsonArray(new string('x', 5000)) };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WriteFixture", args));
            var row = Card("WriteFixture", args)["rows"]![0]!;
            Assert.Equal(5000, (int)row["byteLength"]!);
            Assert.Equal(PendingApproval.Hash(new string('x', 5000)), (string?)row["sha256"]);
        }

        [Fact]
        public void Long_credential_parameter_is_masked_not_refused()
        {
            var args = Writes(1);
            args["password"] = new string('p', 5000);
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            var card = Card("WritePlcWebVars", args);
            Assert.Equal(CallJournalPayload.Hidden, (string?)card["password"]);
            Assert.Equal(1, (int)card["$masked"]!);
            Assert.DoesNotContain(new string('p', 64), card.ToJsonString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Long_output_path_is_shown_in_full_and_not_refused()
        {
            // The caller's path is longer than the card summarises; the card shows its full path, which is short.
            string separator = Path.DirectorySeparatorChar.ToString();
            string path = string.Concat(Enumerable.Repeat("x" + separator + ".." + separator, 1000)) + "snapshot.json";
            var args = new JsonObject { ["action"] = "exportSnapshot", ["exportPath"] = path };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("ManagePlcDataBlockSnapshot", args));
            Assert.Equal(Path.GetFullPath(path), (string?)Card("ManagePlcDataBlockSnapshot", args)["exportPath"]);
        }

        [Fact]
        public void Host_added_download_target_is_not_refused()
        {
            var args = new JsonObject { ["softwarePath"] = "PLC_1", ["targetIpAddress"] = "192.168.0.1", ["confirmDownload"] = true };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("DownloadPlc", args));
            Assert.Equal("192.168.0.1", (string?)Card("DownloadPlc", args)["onlineTarget"]!["targetIpAddress"]);
        }

        [Theory]
        [InlineData("WritePlcWebVars")]
        [InlineData("WriteUnifiedRuntimeTags")]
        [InlineData("WritePlcSimAdvancedTags")]
        [InlineData("InvokeUnifiedOpenPipe")]
        public void Online_write_value_is_shown_whatever_the_tag_name_reads_like(string tool)
        {
            var args = Tags(tool, ("\"Pump\".Pump_WD_Enable", true));
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal(tool, args));
            var card = Card(tool, args);
            Assert.True((bool)Listed(tool, card)[0]!["value"]!);
            Assert.Equal(0, (int)card["$masked"]!);
        }

        [Theory]
        [InlineData("WritePlcWebVars")]
        [InlineData("WriteUnifiedRuntimeTags")]
        [InlineData("WritePlcSimAdvancedTags")]
        [InlineData("InvokeUnifiedOpenPipe")]
        public void Equal_values_beside_a_tag_named_like_a_credential_are_shown(string tool)
        {
            var args = Tags(tool, ("Pump_WD_Enable", "1"), ("Line1", "1"));
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal(tool, args));
            var listed = Listed(tool, Card(tool, args));
            Assert.Equal(new[] { "1", "1" }, listed.Select(item => (string?)item!["value"]));
        }

        [Fact]
        public void Other_cards_and_the_journal_still_mask_a_value_named_like_a_credential()
        {
            var rows = new JsonObject { ["rows"] = new JsonArray(new JsonObject { ["name"] = "password", ["value"] = "x" }) };
            Assert.Equal(CallJournalPayload.Hidden, (string?)Card("WriteFixture", rows)["rows"]![0]!["value"]);
            var writes = Tags("WritePlcWebVars", ("password", "x"));
            Assert.Equal(CallJournalPayload.Hidden, (string?)JsonNode.Parse(CallJournalPayload.Sanitize(writes.ToJsonString()))!["writes"]![0]!["value"]);
        }

        [Fact]
        public void Online_write_field_named_like_a_credential_is_refused_not_hidden()
        {
            var pipe = new JsonObject { ["confirmWrite"] = true, ["dryRun"] = false, ["request"] = new JsonObject { ["message"] = "SetAlarmState",
                ["params"] = new JsonObject { ["AlarmPassword"] = 1 } } };
            Assert.Equal(("request", PendingApproval.OnlineWriteMaskedNameMessage), PendingApproval.OnlineWriteDisplayRefusal("InvokeUnifiedOpenPipe", pipe));
            var web = Writes(1);
            web["writes"]![0]!["apiKey"] = "x";
            Assert.Equal(("writes", PendingApproval.OnlineWriteMaskedNameMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", web));
            // A credential-named parameter the tool does not declare is refused as well.
            var runtime = Writes(1);
            runtime["password"] = "x";
            Assert.Equal(("password", PendingApproval.OnlineWriteMaskedNameMessage),
                PendingApproval.OnlineWriteDisplayRefusal("WriteUnifiedRuntimeTags", runtime));
        }

        [Fact]
        public void Declared_credential_parameters_stay_masked_and_allowed()
        {
            var args = new JsonObject { ["softwarePath"] = "PLC_1", ["targetIpAddress"] = "192.168.0.1", ["confirmDownload"] = true,
                ["password"] = "p-1", ["moduleAccessPassword"] = "p-2", ["blockBindingPassword"] = "p-3", ["masterSecretPassword"] = "p-4" };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("DownloadPlc", args));
            var card = Card("DownloadPlc", args);
            foreach (string name in new[] { "password", "moduleAccessPassword", "blockBindingPassword", "masterSecretPassword" })
                Assert.Equal(CallJournalPayload.Hidden, (string?)card[name]);
            Assert.Equal(4, (int)card["$masked"]!);
            var web = Writes(1);
            web["password"] = "p-1";
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", web));
            Assert.Equal(1, (int)Card("WritePlcWebVars", web)["$masked"]!);
        }

        private static JsonObject Tags(string tool, params (string Name, JsonNode Value)[] tags)
        {
            var items = new JsonArray(tags.Select(tag => (JsonNode)new JsonObject { ["name"] = tag.Name, ["value"] = tag.Value }).ToArray());
            return tool switch
            {
                "WritePlcSimAdvancedTags" => new JsonObject { ["values"] = items },
                "InvokeUnifiedOpenPipe" => new JsonObject { ["confirmWrite"] = true, ["dryRun"] = false,
                    ["request"] = new JsonObject { ["message"] = "WriteTag", ["params"] = new JsonObject { ["tags"] = items } } },
                _ => new JsonObject { ["writes"] = items }
            };
        }

        private static JsonArray Listed(string tool, JsonNode card) => tool switch
        {
            "WritePlcSimAdvancedTags" => card["values"]!.AsArray(),
            "InvokeUnifiedOpenPipe" => card["request"]!["params"]!["tags"]!.AsArray(),
            _ => card["writes"]!.AsArray()
        };

        private static JsonNode Card(string tool, JsonObject args)
            => JsonNode.Parse(PendingApproval.Create("fixture", "21", tool, args.ToJsonString(), null, 30).ParametersJson)!;

        private static JsonObject Writes(params JsonNode[] values) => new JsonObject
        {
            ["writes"] = new JsonArray(values.Select((value, i) => (JsonNode)new JsonObject { ["name"] = "Tag_" + i, ["value"] = value }).ToArray())
        };
    }
}
