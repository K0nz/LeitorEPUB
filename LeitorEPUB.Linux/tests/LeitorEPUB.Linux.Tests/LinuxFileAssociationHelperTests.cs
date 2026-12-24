using System.Text;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class LinuxFileAssociationHelperTests
{
    [Fact]
    public void BuildDesktopEntry_CreatesLauncherWithAllBookMimeTypesAndExec()
    {
        var entry = FileAssociationHelper.BuildDesktopEntry("\"/opt/Leitor EPUB/LeitorEPUB\"");

        Assert.Contains("[Desktop Entry]", entry);
        Assert.Contains("Type=Application", entry);
        Assert.Contains("Exec=\"/opt/Leitor EPUB/LeitorEPUB\" %U", entry);
        Assert.Equal(
            new[]
            {
                "application/epub+zip",
                "application/x-mobipocket-ebook",
                "application/vnd.amazon.mobi8-ebook",
                "text/markdown"
            },
            FileAssociationHelper.MimeTypes);
        Assert.Contains(
            "MimeType=application/epub+zip;application/x-mobipocket-ebook;" +
            "application/vnd.amazon.mobi8-ebook;text/markdown;",
            entry);
        Assert.DoesNotContain("text/html", entry, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("xhtml", entry, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Terminal=false", entry);
        Assert.Contains("Icon=leitor-epub", entry);
        Assert.Contains("[Desktop Action open]", entry);
        Assert.Contains("Exec=\"/opt/Leitor EPUB/LeitorEPUB\" %f", entry);
    }

    [Theory]
    [InlineData("/opt/LeitorEPUB", "\"/opt/LeitorEPUB\"")]
    [InlineData("/opt/Leitor EPUB/app", "\"/opt/Leitor EPUB/app\"")]
    [InlineData("/tmp/a\"b", "\"/tmp/a\\\"b\"")]
    [InlineData("/tmp/a\\b", "\"/tmp/a\\\\b\"")]
    [InlineData("/tmp/$HOME", "\"/tmp/\\$HOME\"")]
    [InlineData("/tmp/`id`", "\"/tmp/\\`id\\`\"")]
    public void QuoteExecArgument_FollowsDesktopEntryEscaping(string path, string expected)
    {
        Assert.Equal(expected, FileAssociationHelper.QuoteExecArgument(path));
    }

    [Fact]
    public void BuildExecCommand_UsesQuotedAppOrDotnetPlusDll()
    {
        var appExec = FileAssociationHelper.BuildExecCommand(
            "/opt/Leitor EPUB/LeitorEPUB", "/opt/Leitor EPUB/LeitorEPUB.dll");
        Assert.Equal("\"/opt/Leitor EPUB/LeitorEPUB\"", appExec);

        var dotnetExec = FileAssociationHelper.BuildExecCommand(
            "/usr/bin/dotnet", "/home/user/LeitorEPUB.dll");
        Assert.Equal("\"/usr/bin/dotnet\" \"/home/user/LeitorEPUB.dll\"", dotnetExec);
    }

    [Fact]
    public void Register_WritesDesktopEntryAndMimeAppsForBookTypesOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), "leitor-epub-assoc-" + Guid.NewGuid().ToString("N"));
        var oldData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var oldConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var oldDesktop = Environment.GetEnvironmentVariable("XDG_DESKTOP_FILE");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(root, "data"));
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(root, "config"));
        Environment.SetEnvironmentVariable("XDG_DESKTOP_FILE", null);

        try
        {
            Directory.CreateDirectory(Path.Combine(root, "config"));
            File.WriteAllText(
                Path.Combine(root, "config", "mimeapps.list"),
                "[Default Applications]\n" +
                "text/html=firefox.desktop;leitor-epub.desktop;outro.desktop;\n" +
                "application/xhtml+xml=leitor-epub.desktop;\n" +
                "text/plain=org.gnome.gedit.desktop;\n" +
                "application/pdf=org.gnome.Evince.desktop;\n",
                new UTF8Encoding(false));

            var registered = FileAssociationHelper.Register(out var error);

            Assert.True(registered, error);
            var desktopPath = Path.Combine(root, "data", "applications", FileAssociationHelper.DesktopId);
            Assert.True(File.Exists(desktopPath));
            var entry = File.ReadAllText(desktopPath, Encoding.UTF8);
            foreach (var mimeType in FileAssociationHelper.MimeTypes)
                Assert.Contains(mimeType + ";", entry);
            Assert.Contains("Leitor EPUB", entry);
            Assert.DoesNotContain("text/html", entry, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("xhtml", entry, StringComparison.OrdinalIgnoreCase);

            var mimeApps = Path.Combine(root, "config", "mimeapps.list");
            Assert.True(File.Exists(mimeApps));
            var contents = File.ReadAllText(mimeApps, Encoding.UTF8);
            foreach (var mimeType in FileAssociationHelper.MimeTypes)
                Assert.Contains(mimeType + "=" + FileAssociationHelper.DesktopId, contents);
            Assert.Contains("text/html=firefox.desktop;outro.desktop;", contents);
            Assert.DoesNotContain("application/xhtml+xml=", contents);
            Assert.Contains("text/plain=org.gnome.gedit.desktop;", contents);
            Assert.Contains("application/pdf=org.gnome.Evince.desktop;", contents);

            Assert.True(FileAssociationHelper.IsDefaultForAllFormats);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldData);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", oldConfig);
            Environment.SetEnvironmentVariable("XDG_DESKTOP_FILE", oldDesktop);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
