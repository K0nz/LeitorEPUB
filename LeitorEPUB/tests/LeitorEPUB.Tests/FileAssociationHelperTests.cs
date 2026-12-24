using System;
using LeitorEPUB.Helpers;
using Microsoft.Win32;
using Xunit;

namespace LeitorEPUB.Tests;

public class FileAssociationHelperTests
{
    [Fact]
    public void RegisterCore_AssociaApenasFormatosDeLivro()
    {
        var root = $@"Software\LeitorEPUB.Tests\{Guid.NewGuid():N}";
        var classes = root + @"\Classes";
        const string epubProgId = "LeitorEPUB.Epub";
        const string bookProgId = "LeitorEPUB.Book";
        try
        {
            using (var stale = Registry.CurrentUser.CreateSubKey(
                classes + @"\Applications\LeitorEPUB.exe\shell\open\command"))
            {
                stale.SetValue(null, "\"C:\\Copias\\Antigas\\LeitorEPUB.exe\" \"%1\"");
            }

            var executable = @"C:\Apps\Leitor EPUB\LeitorEPUB.exe";
            var registered = FileAssociationHelper.RegisterCore(
                executable,
                classes,
                root + @"\Capabilities",
                root + @"\RegisteredApplications",
                out var error);

            Assert.True(registered, error);
            Assert.Null(error);

            using (var legacy = Registry.CurrentUser.OpenSubKey(
                classes + @"\Applications\LeitorEPUB.exe\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", legacy?.GetValue(null)?.ToString());
            }

            using (var legacyKey = Registry.CurrentUser.OpenSubKey(
                classes + @"\Applications\LeitorEPUB.exe"))
            {
                Assert.Equal("LeitorEPUB", legacyKey?.GetValue("FriendlyAppName")?.ToString());
            }

            using (var epubProg = Registry.CurrentUser.OpenSubKey(
                classes + @"\" + epubProgId + @"\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", epubProg?.GetValue(null)?.ToString());
            }

            using (var bookProg = Registry.CurrentUser.OpenSubKey(
                classes + @"\" + bookProgId + @"\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", bookProg?.GetValue(null)?.ToString());
            }

            using var capabilities = Registry.CurrentUser.OpenSubKey(
                root + @"\Capabilities\FileAssociations");
            Assert.NotNull(capabilities);

            Assert.Equal(11, FileDropHelper.SupportedExtensions.Count);
            Assert.Equal(
                new[] { ".epub", ".mobi", ".azw3", ".azw", ".prc", ".md", ".markdown" },
                FileDropHelper.AssociatedExtensions);

            foreach (var extension in FileDropHelper.AssociatedExtensions)
            {
                var expectedProgId = extension == ".epub" ? epubProgId : bookProgId;

                using var extensionKey = Registry.CurrentUser.OpenSubKey(classes + @"\" + extension);
                Assert.NotNull(extensionKey);
                Assert.Equal(expectedProgId, extensionKey?.GetValue(null)?.ToString());

                using var openWith = extensionKey?.OpenSubKey("OpenWithProgids");
                Assert.NotNull(openWith?.GetValue(expectedProgId));

                Assert.Equal(expectedProgId, capabilities?.GetValue(extension)?.ToString());
            }

            foreach (var extension in new[] { ".html", ".htm", ".xhtml", ".xht", ".txt" })
            {
                using var extensionKey = Registry.CurrentUser.OpenSubKey(classes + @"\" + extension);
                Assert.Null(extensionKey);
                Assert.Null(capabilities?.GetValue(extension));
            }

            using (var registeredApps = Registry.CurrentUser.OpenSubKey(
                root + @"\RegisteredApplications"))
            {
                Assert.Equal(root + @"\Capabilities", registeredApps?.GetValue("LeitorEPUB")?.ToString());
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void RegisterCore_RemoveHtmlLegadoDoLeitorSemAlterarOutrosPadroes()
    {
        var root = $@"Software\LeitorEPUB.Tests\{Guid.NewGuid():N}";
        var classes = root + @"\Classes";
        const string bookProgId = "LeitorEPUB.Book";
        try
        {
            using (var html = Registry.CurrentUser.CreateSubKey(classes + @"\.html"))
            {
                html.SetValue(null, "ChromeHTML");
                using var openWith = html.CreateSubKey("OpenWithProgids");
                openWith.SetValue("ChromeHTML", Array.Empty<byte>(), RegistryValueKind.Binary);
                openWith.SetValue(bookProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var htm = Registry.CurrentUser.CreateSubKey(classes + @"\.htm"))
            {
                htm.SetValue(null, bookProgId);
                using var openWith = htm.CreateSubKey("OpenWithProgids");
                openWith.SetValue(bookProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var xhtml = Registry.CurrentUser.CreateSubKey(classes + @"\.xhtml"))
            {
                xhtml.SetValue(null, bookProgId);
                using var openWith = xhtml.CreateSubKey("OpenWithProgids");
                openWith.SetValue("Outro.Xhtml", Array.Empty<byte>(), RegistryValueKind.Binary);
                openWith.SetValue(bookProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var xht = Registry.CurrentUser.CreateSubKey(classes + @"\.xht"))
            {
                xht.SetValue(null, "Outro.Xht");
                using var openWith = xht.CreateSubKey("OpenWithProgids");
                openWith.SetValue(bookProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var txt = Registry.CurrentUser.CreateSubKey(classes + @"\.txt"))
            {
                txt.SetValue(null, "txtfile");
                using var openWith = txt.CreateSubKey("OpenWithProgids");
                openWith.SetValue("txtfile", Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var capabilities = Registry.CurrentUser.CreateSubKey(
                root + @"\Capabilities\FileAssociations"))
            {
                capabilities.SetValue(".html", bookProgId);
                capabilities.SetValue(".htm", bookProgId);
                capabilities.SetValue(".xhtml", bookProgId);
                capabilities.SetValue(".xht", "Outro.Xht");
            }

            var registered = FileAssociationHelper.RegisterCore(
                @"C:\Apps\LeitorEPUB.exe",
                classes,
                root + @"\Capabilities",
                root + @"\RegisteredApplications",
                out var error);

            Assert.True(registered, error);
            Assert.Null(error);

            using (var html = Registry.CurrentUser.OpenSubKey(classes + @"\.html"))
            {
                Assert.Equal("ChromeHTML", html?.GetValue(null)?.ToString());
                using var openWith = html?.OpenSubKey("OpenWithProgids");
                Assert.NotNull(openWith?.GetValue("ChromeHTML"));
                Assert.Null(openWith?.GetValue(bookProgId));
            }

            using (var htm = Registry.CurrentUser.OpenSubKey(classes + @"\.htm"))
            {
                Assert.Null(htm?.GetValue(null));
                Assert.Null(htm?.OpenSubKey("OpenWithProgids"));
            }

            using (var xhtml = Registry.CurrentUser.OpenSubKey(classes + @"\.xhtml"))
            {
                Assert.Null(xhtml?.GetValue(null));
                using var openWith = xhtml?.OpenSubKey("OpenWithProgids");
                Assert.NotNull(openWith?.GetValue("Outro.Xhtml"));
                Assert.Null(openWith?.GetValue(bookProgId));
            }

            using (var xht = Registry.CurrentUser.OpenSubKey(classes + @"\.xht"))
            {
                Assert.Equal("Outro.Xht", xht?.GetValue(null)?.ToString());
                using var openWith = xht?.OpenSubKey("OpenWithProgids");
                Assert.Null(openWith?.GetValue(bookProgId));
            }

            using (var txt = Registry.CurrentUser.OpenSubKey(classes + @"\.txt"))
            {
                Assert.Equal("txtfile", txt?.GetValue(null)?.ToString());
                using var openWith = txt?.OpenSubKey("OpenWithProgids");
                Assert.NotNull(openWith?.GetValue("txtfile"));
                Assert.Null(openWith?.GetValue(bookProgId));
            }

            using var associations = Registry.CurrentUser.OpenSubKey(
                root + @"\Capabilities\FileAssociations");
            Assert.NotNull(associations);
            Assert.Null(associations?.GetValue(".html"));
            Assert.Null(associations?.GetValue(".htm"));
            Assert.Null(associations?.GetValue(".xhtml"));
            Assert.Equal("Outro.Xht", associations?.GetValue(".xht")?.ToString());
            Assert.Null(associations?.GetValue(".txt"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void RegisterCore_RecusaExecutavelVazio()
    {
        var root = $@"Software\LeitorEPUB.Tests\{Guid.NewGuid():N}";
        try
        {
            var registered = FileAssociationHelper.RegisterCore(
                "   ",
                root + @"\Classes",
                root + @"\Capabilities",
                root + @"\RegisteredApplications",
                out var error);

            Assert.False(registered);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}
