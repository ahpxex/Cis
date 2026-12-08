using System.Text;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// How a message is cut into the system log's entries. That they reach the log in full through <c>vsyslog</c> (every
/// part, Chinese text, <c>%</c> and a NUL intact) was checked with <c>log show</c> after crashing an app whose standard
/// error went nowhere; not in a test, as reading the log store takes seconds and what it keeps is up to the system.
/// </summary>
public class SystemLogTests
{
    [Fact]
    public void A_message_that_fits_is_one_entry_as_it_is()
    {
        Assert.Equal(["The application failed: 100% %s\nat line 1"], SystemLog.Entries("The application failed: 100% %s\nat line 1"));
        Assert.Equal([""], SystemLog.Entries(""));
    }

    [Fact]
    public void A_NUL_is_written_out_rather_than_ending_the_entry()
    {
        Assert.Equal(["before \\0 after"], SystemLog.Entries("before \0 after"));
    }

    [Fact]
    public void A_stack_trace_is_numbered_entries_of_whole_lines_each_within_the_limit()
    {
        var lines = Enumerable.Range(0, 80).Select(i => $"   at Some.Namespace.Type.Method{i}(Int32 n) in /src/File.cs:line {i}").ToList();
        var message = "System.InvalidOperationException: 失败了\n" + string.Join('\n', lines);

        var entries = SystemLog.Entries(message);

        Assert.True(entries.Count > 1);
        var rejoined = new StringBuilder();
        for (var i = 0; i < entries.Count; i++)
        {
            Assert.True(Encoding.UTF8.GetByteCount(entries[i]) <= SystemLog.EntryBytes, $"entry {i} is {Encoding.UTF8.GetByteCount(entries[i])} bytes");
            var numbering = $"({i + 1}/{entries.Count}) ";
            Assert.StartsWith(numbering, entries[i]);
            if (i > 0) rejoined.Append('\n');
            rejoined.Append(entries[i].AsSpan(numbering.Length));
        }
        // Cut only between lines, so the parts put back together are the message.
        Assert.Equal(message, rejoined.ToString());
    }

    [Fact]
    public void A_line_longer_than_an_entry_is_cut_between_characters()
    {
        // Three bytes a character, and four for each surrogate pair: no cut may fall inside either.
        var line = string.Concat(Enumerable.Repeat("中😀", 400));

        var parts = SystemLog.Split(line, 100);

        Assert.All(parts, part =>
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(part), 1, 100);
            Assert.False(char.IsHighSurrogate(part[^1]), "a part ends inside a surrogate pair");
            Assert.False(char.IsLowSurrogate(part[0]), "a part starts inside a surrogate pair");
        });
        Assert.Equal(line, string.Concat(parts));
        // Filled to the brim: only the last part has room for another character.
        Assert.All(parts[..^1], part => Assert.True(Encoding.UTF8.GetByteCount(part) > 100 - 4));
    }

    [Fact]
    public void Lines_join_parts_while_they_fit_and_a_long_line_starts_its_own()
    {
        var parts = SystemLog.Split("aaaa\nbbbb\ncccc\n" + new string('x', 25) + "\ndd", 10);

        Assert.Equal(["aaaa\nbbbb", "cccc", "xxxxxxxxxx", "xxxxxxxxxx", "xxxxx\ndd"], parts);
    }

    [Fact]
    public void Empty_lines_are_kept()
    {
        Assert.Equal(["a\n\n\nb"], SystemLog.Split("a\n\n\nb", 10));
        Assert.Equal(["\n"], SystemLog.Split("\n", 10));
    }
}
