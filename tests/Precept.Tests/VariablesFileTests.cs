using System.Text;

namespace Precept.Tests;

/// <summary>
/// Covers the two formats <c>--precept-variables</c> reads. The cases with odd-looking values are the
/// VS Code extension's own, because a file it exports has to mean the same thing here.
/// </summary>
[TestSuite("Variables file")]
[TestCategory("unit")]
public class VariablesFileTests
{
    private const string Xml =
        "<RunSettings><RunConfiguration><EnvironmentVariables>{0}</EnvironmentVariables></RunConfiguration></RunSettings>";

    private static void Holds(string text, params (string Name, string Value)[] expected)
    {
        var result = VariablesFile.Parse(text);

        Check.Equal(null, result.Error, "the text is valid");
        Check.Equal(expected.Length, result.Variables.Count, "nothing extra was read");
        foreach (var (name, value) in expected)
        {
            Check.Equal(value, result.Variables.GetValueOrDefault(name), $"the value of {name}");
        }
    }

    private static void RefusedAt(int line, string text)
    {
        var result = VariablesFile.Parse(text);

        Check.True(result.Error is not null, "it is refused");
        Check.Contains($"line {line}:", result.Error!, "at the line that is wrong");
        Check.Equal(0, result.Variables.Count, "and nothing is half-applied");
    }

    // KEY=VALUE lines.

    [Test("Comments, export prefixes, quotes and multiline values are read")]
    public void DotEnvSyntax() =>
        Holds(
            string.Join("\r\n",
                "# comment",
                "export TOKEN = abc= # inline comment",
                "PASSWORD=' leading # trailing ' # another comment",
                "MULTILINE=\"line one\\nline two",
                "line three\"",
                "EMPTY= # unset value",
                "REFERENCE=${TOKEN}",
                ""),
            ("TOKEN", "abc="),
            ("PASSWORD", " leading # trailing "),
            ("MULTILINE", "line one\nline two\r\nline three"),
            ("EMPTY", ""),
            ("REFERENCE", "${TOKEN}"));

    [Test("The first equals sign splits, and values need not be ASCII")]
    public void DotEnvFirstEquals() =>
        Holds("CONN=Server=x;Key=abc==\nA=пароль✓", ("CONN", "Server=x;Key=abc=="), ("A", "пароль✓"));

    [Test("What the extension exports is read back unchanged")]
    public void DotEnvExported() =>
        Holds(
            "ALL_QUOTES=\" '\\\"`\\\\n\\r\\n \"\nEMPTY=\nHASH='some#thing'\nMULTILINE=\"one\\r\\ntwo\"\nSPACES='  café  '\nTICKS=`it's \"so\"`\n",
            ("ALL_QUOTES", " '\"`\\n\r\n "),
            ("EMPTY", ""),
            ("HASH", "some#thing"),
            ("MULTILINE", "one\r\ntwo"),
            ("SPACES", "  café  "),
            ("TICKS", "it's \"so\""));

    [Test("A malformed or repeated assignment is refused at its line")]
    public void DotEnvRefused()
    {
        RefusedAt(3, "GOOD='first\nsecond'\nGOOD=duplicate");
        RefusedAt(1, "GOOD=\"unclosed\nOTHER=value");
        RefusedAt(1, "1BAD=value");
        RefusedAt(2, "A=1\nnonsense");
    }

    // .runsettings

    [Test("Only the run configuration's variables are read, as text")]
    public void XmlVariables() =>
        Holds(
            """
            <?xml version="1.0"?>
            <RunSettings>
              <RunConfiguration>
                <EnvironmentVariables>
                  <!-- a comment -->
                  <PADDED> 0007 </PADDED>
                  <SPACES>  </SPACES>
                  <EMPTY />
                  <TOKEN><![CDATA[<a&b>]]>&#10;&#x1f642;&amp;lt;</TOKEN>
                </EnvironmentVariables>
              </RunConfiguration>
              <Other><EnvironmentVariables><IGNORED>yes</IGNORED></EnvironmentVariables></Other>
            </RunSettings>
            """,
            ("PADDED", " 0007 "),
            ("SPACES", "  "),
            ("EMPTY", ""),
            ("TOKEN", "<a&b>\n🙂&lt;"));

    [Test("XML that is malformed, or holds anything but named text, is refused at its line")]
    public void XmlRefused()
    {
        RefusedAt(1, "<RunSettings>");
        RefusedAt(1, "<Project />");
        RefusedAt(1, string.Format(Xml, "<A-B>ignored</A-B>"));
        RefusedAt(2, string.Format(Xml, "<A>one</A>\n<A>two</A>"));
        RefusedAt(1, string.Format(Xml, "<A><B/></A>"));
        RefusedAt(1, string.Format(Xml, "<A>&unknown;</A>"));
        RefusedAt(3, "\n\n" + string.Format(Xml, "<A-B />"));
    }

    [Test("Content decides the format, not the extension")]
    public void FormatFollowsContent()
    {
        Holds("\uFEFF \n" + string.Format(Xml, "<A>1</A>"), ("A", "1"));
        Holds("\uFEFFA=<b>", ("A", "<b>"));
    }

    [Test("XML without variables is valid and empty")]
    public void XmlWithoutTheSection()
    {
        var result = VariablesFile.Parse("<RunSettings><MSTest><Parallelize /></MSTest></RunSettings>");

        Check.True(result.Error is null && result.Variables.Count == 0, "nothing to apply is not an error");
        Check.True(result.HasOtherSettings, "MSTest is a setting of another kind");
        Check.True(
            VariablesFile.Parse("<RunSettings><RunConfiguration><MaxCpuCount>1</MaxCpuCount></RunConfiguration></RunSettings>").HasOtherSettings,
            "and so is a run setting beside the variables");
        Check.False(VariablesFile.Parse(string.Format(Xml, "<A>1</A>")).HasOtherSettings, "only variables here");
    }

    [Test("No error ever quotes the file")]
    public void ErrorsHideContent()
    {
        string[] broken =
        [
            "A=\"hunter2", "hunter2", "A=1\nA=hunter2", "1A=hunter2", "hunter-2=x",
            "<RunSettings><hunter2></RunSettings>",
            string.Format(Xml, "<A>hunter2</A><A>hunter2</A>"),
            string.Format(Xml, "<A><B>hunter2</B></A>"),
            "<!DOCTYPE x [<!ENTITY e \"hunter2\">]>" + string.Format(Xml, "<A>&e;</A>"),
        ];

        foreach (var text in broken)
        {
            var result = VariablesFile.Parse(text);

            Check.True(result.Error is not null, "it is refused");
            Check.False(result.Error!.Contains("hunter", StringComparison.Ordinal), "without quoting it");
            Check.Contains("line ", result.Error, "and says where");
            Check.Equal(0, result.Variables.Count, "nothing is half-applied");
        }
    }

    // The file itself.

    [Test("A UTF-16 file reads normally")]
    public void Utf16()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-16\"?>\n" + string.Format(Xml, "<A>é</A>"), Encoding.Unicode);

            var result = VariablesFile.Read(path);

            Check.Equal(null, result.Error, "Windows editors save this way");
            Check.Equal("é", result.Variables["A"], "the value");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test("A file in another encoding is refused rather than misread")]
    public void NotUtf8()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. "P=caf"u8, 0xE9]);

            Check.Contains("UTF-8", VariablesFile.Read(path).Error ?? "", "a password with one wrong letter fails a long way from here");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test("The end of a wrapped value is not taken for a variable")]
    public void WrappedBase64() => RefusedAt(2, "SECRET=abc\nZGVmZ2hpamts==");

    [Test("A missing file is an error, not a throw")]
    public void MissingFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.env");

        Check.Contains(path, VariablesFile.Read(path).Error!, "the reader is told which file");
    }

    [Test("A folder is an error, not a throw")]
    public void Folder() =>
        Check.Contains("folder", VariablesFile.Read(Path.GetTempPath()).Error!, "it exists and cannot be read as a file");
}
