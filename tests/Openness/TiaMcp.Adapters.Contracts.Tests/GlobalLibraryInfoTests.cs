using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using TiaMcp.Adapters.Libraries;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests
{
    public sealed class GlobalLibraryInfoTests
    {
        private sealed class KnownLibraries : List<GlobalLibraryInfo>, IList<GlobalLibraryInfo>
        {
            GlobalLibraryInfo IList<GlobalLibraryInfo>.this[int index]
            {
                get => index == 1 ? throw new InvalidOperationException("Library entry unavailable.") : this[index];
                set => this[index] = value;
            }
        }

        [Theory, InlineData(false), InlineData(true)]
        public void Unavailable_master_copy_contents_leave_the_next_row_intact(bool failWhileEnumerating)
        {
            var reads = new List<string>();
            var content = new MasterCopyContentDescription("PLC_1", typeof(string));
            var error = new InvalidOperationException("Read failed.", new IOException("Content unavailable."));
            IEnumerable<MasterCopyContentDescription> Interrupted()
            {
                yield return content;
                throw error;
            }
            var copies = new[] {
                new MasterCopy("Fault", reads, () => failWhileEnumerating ? Interrupted() : throw error),
                new MasterCopy("Good", reads, () => new[] { content })
            };
            var rows = copies.Select(copy => LibraryOperations.MasterCopyRow(copy, value =>
            {
                reads.Add("render");
                return ((DateTime)value!).Year;
            })).ToArray();
            Assert.Equal(new[] { "Fault.name", "Fault.author", "Fault.creationDate", "render", "Fault.contents",
                "Good.name", "Good.author", "Good.creationDate", "render", "Good.contents" }, reads);
            Assert.Equal(new[] { "Fault", "Good" }, rows.Select(r => r["name"]));
            Assert.All(rows, row => {
                Assert.Equal("Editor", row["author"]);
                Assert.Equal(2026, row["creationDate"]);
            });
            Assert.Equal(new[] { "name", "author", "creationDate", "contentsError" }, rows[0].Keys);
            Assert.Equal("Content unavailable.", rows[0]["contentsError"]);
            Assert.Equal(new[] { "name", "author", "creationDate", "contents" }, rows[1].Keys);
            var item = Assert.IsType<Dictionary<string, object?>>(Assert.Single(Assert.IsType<List<object?>>(rows[1]["contents"])));
            Assert.Equal(new[] { "contentName", "contentType" }, item.Keys);
            Assert.Equal("PLC_1", item["contentName"]);
            Assert.Equal(typeof(string).FullName, item["contentType"]);
        }

        [Fact]
        public void Infos_retain_each_slot_and_preserve_readable_fields_after_an_error()
        {
            var infos = new KnownLibraries { new("System"), new("Unavailable"), new("Corporate") { PathUnavailable = true },
                null!, new("User") };
            var meta = new Dictionary<string, object?>();
            GlobalLibraryInfoRows.Read(infos, meta);

            Assert.Equal(5, meta["actualCount"]);
            Assert.Equal(false, meta["dataComplete"]);
            Assert.Equal(true, meta["apiCallSuccess"]);
            Assert.Equal(false, meta["truncated"]);
            var rows = Assert.IsType<List<object?>>(meta["records"]).Cast<Dictionary<string, object?>>().ToArray();
            Assert.Equal("System", rows[0]["name"]);
            Assert.Equal(typeof(GlobalLibraryInfo).FullName, rows[0]["elementType"]);
            Assert.Null(rows[1]["elementType"]);
            Assert.Contains("Library entry unavailable", Errors(1)["entry"]);
            Assert.Equal("Corporate", rows[2]["name"]);
            Assert.Equal(typeof(GlobalLibraryInfo).FullName, rows[2]["elementType"]);
            Assert.Null(rows[2]["path"]);
            Assert.Contains("Library path unavailable", Errors(2)["path"]);
            Assert.Contains("null entry", Errors(3)["entry"]);
            Assert.Equal("User", rows[4]["name"]);
            Assert.Equal(new[] { "infos[1]", "infos[2].path", "infos[3]" }, Assert.IsType<List<string>>(meta["unavailableFields"]));
            Dictionary<string, string> Errors(int index) => Assert.IsType<Dictionary<string, string>>(rows[index]["readErrors"]);
        }
    }
}

namespace Siemens.Engineering.Library.MasterCopies
{
    public sealed record MasterCopyContentDescription(string ContentName, Type? ContentType);

    public sealed class MasterCopy(string name, List<string> reads, Func<IEnumerable<MasterCopyContentDescription>> contents)
    {
        public string Name { get { reads.Add(name + ".name"); return name; } }
        public string Author { get { reads.Add(name + ".author"); return "Editor"; } }
        public DateTime CreationDate { get { reads.Add(name + ".creationDate"); return new DateTime(2026, 1, 1); } }
        public IEnumerable<MasterCopyContentDescription> ContentDescriptions { get { reads.Add(name + ".contents"); return contents(); } }
    }
}

namespace Siemens.Engineering.Library
{
    public sealed class GlobalLibraryInfo(string name)
    {
        public string Name => name;
        public bool PathUnavailable { get; set; }
        public FileInfo? Path => PathUnavailable ? throw new InvalidOperationException("Library path unavailable.") : null;
        public string LibraryType => "User";
        public bool IsOpen => false;
    }
}
