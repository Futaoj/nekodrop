// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>Replay appleid --json output using only temporary identity files and no network.</summary>
static class AppleIdSignInSelfTest
{
    internal static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(bool ok, string label)
        {
            if (ok) return;
            Console.Error.WriteLine("FAIL " + label);
            failures++;
        }

        const string retry = "Apple isn't giving the AirDrop token yet (HTTP 503); asking again in 15 s";
        const string cert = "waiting 90 s for Apple to sign the certificate (attempt 1)";
        static string Status(string msg) => new JsonObject { ["ev"] = "status", ["msg"] = msg }.ToJsonString() + "\n";
        var progress = Status("login ok") + Status("iCloud token saved") + Status(retry);
        var seen = new List<string>();
        async Task<AppleIdSession.SignInResult> Replay(string events) => await AppleIdSession.ReadSignInEvents(
            new StringReader(events), TextWriter.Null, e =>
            {
                if ((string?)e["msg"] is { } msg) seen.Add(AppleIdWindow.ProgressText(msg));
            }, _ => throw new InvalidOperationException(), CancellationToken.None) ?? throw new InvalidOperationException("unexpected cancellation");

        Check((await Replay(progress)).Failure != null, "a log ending during retry is incomplete");
        Check(seen.SequenceEqual(["login ok", "iCloud token saved", L.F("aid.tokenWait", "HTTP 503", "15")]), "token retry progress");
        Check(await Replay(progress + """{"ev":"later"}""") == new AppleIdSession.SignInResult(null, true), "saved session still pending");
        Check(await Replay(progress + Status(cert) + """{"ev":"done"}""") == new AppleIdSession.SignInResult(null), "identity ready after retry");
        Check(seen.Last() == L.F("aid.certWait", "90", "1"), "certificate wait progress");
        Check((await Replay("""{"ev":"error","msg":"rejected"}""")).Failure == "rejected", "explicit failure");

        var root = Directory.CreateTempSubdirectory("nekodrop-signin-");
        AppleIdentity.OutForSelfTest = root.FullName;
        try
        {
            const string account = "test@example.invalid";
            var later = new AppleIdSession.SignInResult(null, Pending: true);
            var done = new AppleIdSession.SignInResult(null);
            Check(AppleIdSession.CompleteSignIn(account, done, 0).Failure != null, "done requires identity files");
            Check(AppleIdSession.CompleteSignIn(account, later, 0).Pending &&
                  AppleIdentity.Source == "appleid" && AppleIdentity.Account == account, "deferred session can refresh");
            foreach (var file in new[] { "certificate.der", "key.pk8.der", "validation_record.cms" })
                AppleIdentity.Write(file, "fixture");
            AppleIdentity.Write("source.txt", "mac");
            AppleIdentity.Write("account.txt", "");
            Check(AppleIdSession.CompleteSignIn(account, later, 0).Pending &&
                  AppleIdentity.Source == "mac" && AppleIdentity.Account == "", "later preserves prior identity labels");
            Check(AppleIdSession.CompleteSignIn(account, done, 1).Failure != null &&
                  AppleIdentity.Source == "mac", "failed helper cannot report success");
            Check(AppleIdSession.CompleteSignIn(account, done, 0) == done &&
                  AppleIdentity.Source == "appleid" && AppleIdentity.Account == account, "completed sign-in updates labels");
        }
        finally
        {
            AppleIdentity.OutForSelfTest = null;
            root.Delete(recursive: true);
        }

        using var closed = new CancellationTokenSource();
        var prompt = new TaskCompletionSource<string?>();
        var waiting = AppleIdSession.ReadSignInEvents(new StringReader("""{"ev":"need_code","sent":true}"""),
            TextWriter.Null, _ => { }, _ => prompt.Task, closed.Token);
        closed.Cancel();
        try { await waiting.WaitAsync(TimeSpan.FromSeconds(2)); Check(false, "closed verification prompt reported success"); }
        catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
        catch (TimeoutException) { Check(false, "closed verification prompt left the reader waiting"); }
        if (failures == 0) Console.WriteLine("Apple ID sign-in self-test passed");
        return failures;
    }
}
