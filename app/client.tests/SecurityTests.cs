// SPDX-License-Identifier: GPL-2.0-only
using System.Security.Principal;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace NekoDrop.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("""{"do":"mode","mode":"ondemand"}""", true)]
    [InlineData("""{"do":"card-manual","hw":"PCI\\VEN_14C3&DEV_7925&SUBSYS_E138105B&REV_00","model":"mt7925-e138"}""", true)]
    [InlineData("""{"do":"card-manual","hw":"","model":""}""", true)]
    [InlineData("""{"do":"wifi-forget","ssid":"校园网"}""", true)]
    [InlineData("""{"do":"coex-plan","on":true}""", true)]
    [InlineData("""{"do":"wifi-connect","ssid":"home","password":"example"}""", false)]
    [InlineData("""{"do":"mode","mode":"off","extra":true}""", false)]
    [InlineData("""{"do":"fast-unlock","on":"true"}""", false)]
    [InlineData("""{"do":"card-manual","hw":"..\\file","model":"ax210"}""", false)]
    [InlineData("""{"do":"wifi-forget","ssid":"line\nbreak"}""", false)]
    public void ElevatedHelperAllowsOnlyTypedMachineCommands(string json, bool expected) =>
        Assert.Equal(expected, AdminSettings.Valid(JsonNode.Parse(json)!.AsObject()));

    [Theory]
    [InlineData("ok", 0)]
    [InlineData("denied", 2)]
    [InlineData("card-mismatch", 3)]
    [InlineData("disconnect", 4)]
    public async Task ElevatedSettingsWaitForTheirOwnServiceReply(string scenario, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var id = "nekodrop-settings-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", id, PipeDirection.InOut, PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(timeout.Token);
        await connected;
        var command = new JsonObject { ["do"] = "card-manual", ["hw"] = "", ["model"] = "" };
        var outcome = AdminSettings.Apply(client, [command], timeout.Token);
        using var input = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
        using var output = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
        Assert.Equal(command.ToJsonString(), await input.ReadLineAsync(timeout.Token));
        var barrier = JsonNode.Parse((await input.ReadLineAsync(timeout.Token))!)!.AsObject();
        Assert.Equal("status", (string?)barrier["do"]);
        await output.WriteLineAsync("""{"event":"state","token":"another-request"}""");
        switch (scenario)
        {
            case "ok":
                await output.WriteLineAsync(new JsonObject { ["event"] = "state", ["token"] = (string?)barrier["token"] }.ToJsonString());
                break;
            case "denied":
                await output.WriteLineAsync("""{"event":"card-manual","code":"admin-required","error":"administrator required"}""");
                break;
            case "card-mismatch":
                await output.WriteLineAsync("""{"event":"card-manual","error":"unsupported card"}""");
                break;
            default:
                output.Dispose();
                break;
        }
        Assert.Equal((AdminResult)expected, await outcome);
    }

    [Theory]
    [InlineData("S-1-5-18", true)]
    [InlineData("S-1-5-32-544", true)]
    [InlineData("S-1-5-11", false)]
    [InlineData("S-1-5-32-545", false)]
    public void PipeOwner(string sid, bool expected) =>
        Assert.Equal(expected, ServiceLink.TrustedOwner(new SecurityIdentifier(sid)));

    [Fact]
    public void RejectUserOwnedPipeBeforeFirstCommand()
    {
        using var identity = WindowsIdentity.GetCurrent();
        // This check uses a unique real Windows pipe owned by this account.
        if (identity.User!.IsWellKnown(WellKnownSidType.LocalSystemSid)) return;
        var name = "nekodrop-test-" + Guid.NewGuid().ToString("N");
        var acl = new PipeSecurity();
        acl.SetOwner(identity.User);
        acl.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, acl);
        Assert.Throws<UnauthorizedAccessException>(() => ServiceLink.Connect(name));
    }

    [Fact]
    public async Task ArgumentLinesAreBoundedAndComplete()
    {
        static Task<string[]?> Read(string text) => SingleInstanceIpc.ReadArgs(
            new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken.None);
        Assert.Equal(new[] { "--send", "photo.jpg" }, await Read("--send\u001fphoto.jpg\r\n"));
        Assert.Null(await Read("partial"));
        Assert.Null(await Read(new string('x', 65537) + "\n"));
        Assert.Equal(65536, (await Read(new string('x', 65536) + "\n"))![0].Length);
    }

    [Fact]
    public void SettingsRoundTripAndPreserveInvalidInput()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var settings = new Settings { ServiceId = "012345abcdef" };
            settings.Save(path);
            Assert.Equal(settings.ServiceId, Settings.Load(path).ServiceId);
            File.WriteAllText(path, "{broken");
            Settings.Load(path);
            Assert.Equal("{broken", File.ReadAllText(Assert.Single(dir.GetFiles("*.corrupt")).FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ClosingJobTerminatesOwnedProcess()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            CreateNoWindow = true, ArgumentList = { "/D", "/Q" }
        };
        using var child = System.Diagnostics.Process.Start(start)!;
        try
        {
            using (EngineJob.Attach(child)) Assert.False(child.HasExited);
            Assert.True(child.WaitForExit(5000));
        }
        finally { if (!child.HasExited) child.Kill(true); }
    }

    [Fact]
    public void RedactionPreservesWordsAndHistoryOpensWebUrlsOnly()
    {
        Assert.Equal("<user> joined today", AppleId.RedactName("Jo joined today", "jo", "<user>"));
        Assert.True(TransferHistory.IsWebUrl("https://example.com/"));
        Assert.False(TransferHistory.IsWebUrl("file:///C:/temp/foo"));
    }

    [Fact]
    public async Task OpenControlChangesLanguageWithoutRecreation()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var original = L.Zh ? "zh" : "en";
            try
            {
                L.Use("en");
                var block = (System.Windows.Controls.TextBlock)System.Windows.Markup.XamlReader.Parse("""
                    <TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:l="clr-namespace:NekoDrop;assembly=nekodrop" Text="{l:T accept}"/>
                    """);
                Assert.Equal("Accept", block.Text);
                L.Use("zh");
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { },
                    System.Windows.Threading.DispatcherPriority.DataBind);
                Assert.Equal("接受", block.Text);
                completion.SetResult();
            }
            catch (Exception e) { completion.SetException(e); }
            finally { L.Use(original); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("nekodrop:open")]
    [InlineData("nekodrop:answer?id=abc&accept=1")]
    public void ToastRequiresCurrentToken(string action)
    {
        var uri = new Uri(Shell.Activation(action));
        var token = System.Web.HttpUtility.ParseQueryString(uri.Query)["tok"];
        Assert.Equal(32, token!.Length);
        Assert.True(Shell.ValidActivation(token));
        Assert.False(Shell.ValidActivation(token + "x"));
        Assert.False(Shell.ValidActivation(null));
    }

    [Fact]
    public void DigestBelongsToExactAsset()
    {
        var expected = new string('d', 64);
        var other = new string('a', 64);
        const string path = "/org/app/releases/download/v3/nekodrop-3.0-setup.exe";
        var wrong = $"<li><a href=\"{path}.txt\">notes</a> sha256:{other}</li>";
        var asset = $"<li><a href=\"{path}\">setup</a> sha256:{expected}</li>";
        Assert.Equal(expected, Updater.AssetDigest(wrong + asset, path));
        Assert.Null(Updater.AssetDigest($"<li><a href=\"{path}\">setup</a></li>" + wrong, path));
    }

    [Theory]
    [InlineData(@"..\..\photo.jpg", "photo.jpg")]
    [InlineData("clip.mov:secret", null)]
    [InlineData("..", null)]
    [InlineData("CON.jpg", null)]
    public void IncomingBasename(string raw, string? leaf) => Assert.Equal(leaf, MediaHelper.ReceivedName(raw));

    [Fact]
    public void ExistingFilesStayWithinSelectedFolder()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "file.jpg");
            File.WriteAllText(path, "sample");
            Assert.True(MediaHelper.IsInsideFolder(path, dir.FullName));
            Assert.True(MediaHelper.IsInsideFolder(dir.FullName, dir.FullName, true));
            Assert.False(MediaHelper.IsInsideFolder(dir.FullName, dir.FullName));
            Assert.False(MediaHelper.IsInsideFolder(Path.Combine(dir.FullName, "..", "other"), dir.FullName));
            using var f = File.OpenRead(path);
            Assert.False(InstallerTrust.Verify(f));
        }
        finally { dir.Delete(true); }
    }
}
