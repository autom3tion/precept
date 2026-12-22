extern alias client;

using System.Net;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using SharedStrings = client::Precept.Dashboard.Client.Catalog.SharedStrings;

namespace Precept.Tests;

/// <summary>
/// Covers the encrypted string variables are shared as. The Precept Test Explorer for VS Code made
/// the format, so what matters is that a string of its reads here: one made by its own code is below.
/// </summary>
[TestSuite("Shared variables")]
[TestCategory("unit")]
public class SharedVariablesTests
{
    // Made by encodeEnvShare in precept-vscode/src/precept/envShare.ts. The values are made up.
    private const string FromTheExtension =
        "precept-env:v1:eyJwcm9qZWN0IjoiQWNtZS5UZXN0cyIsImVudmlyb25tZW50Ijoic3RhZ2UiLCJjb3VudCI6M30.Qj9sQ6U-v33yV4oR2ZeevS8Ijb_b8QEMWffjEN5oZ_ZBT9eT-8L6ky3mWFE2XlHw220C2k55b4tNbC_11dEdYMkDhu8OMyYR42l1UTJ0w8MabNx3yF-MJip0QWmYhibF3v6bc4uIs0TcT1oQ9lDxIrI2W9NGNcAeriU5Ssz2AwJnq3I";

    private const string Passphrase = "пароль-✓-\u00E9-123";

    [Test("The key function matches RFC 7914")]
    [TestCase("", "", 16, 1, 1, "77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906")]
    [TestCase("password", "NaCl", 1024, 8, 16, "fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b3731622eaf30d92e22a3886ff109279d9830dac727afb94a83ee6d8360cbdfa2cc0640")]
    [TestCase("pleaseletmein", "SodiumChloride", 16384, 8, 1, "7023bdcb3afd7348461c06cd81fd38ebfda8fbba904f8e3ea9b543f6545da1f2d5432955613f0fcf62d49705242a9af9e61e85dc0d651e40dfcf017b45575887")]
    public void Rfc7914(string password, string salt, int n, int r, int p, string expected) =>
        Check.Equal(expected, Convert.ToHexStringLower(Scrypt.DeriveKey(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), n, r, p, 64)), "the RFC's own vector");

    [Test("A string the VS Code extension made is read here")]
    public void ReadsTheExtension()
    {
        Check.Equal(new SharedStringHeader("Acme.Tests", "stage", 3), SharedStringHeader.Read(FromTheExtension), "what it is for, without the passphrase");

        var read = SharedVariables.Decode(FromTheExtension, Passphrase);
        Check.True(read.Problem is null, "decrypted");
        Check.Equal("k-123", read.Variables["API_KEY"], "a value");
        Check.Equal("пароль✓", read.Variables["PASSWORD"], "any text");

        Check.True(SharedVariables.Decode(FromTheExtension, "пароль-✓-e\u0301-123").Problem is null, "an accent typed as two characters is the same passphrase");
        Check.True(SharedVariables.Decode($" {FromTheExtension[..40]}\n {FromTheExtension[40..]}\r\n", Passphrase).Problem is null, "a chat client may break the line");
    }

    [Test("A string made here opens again, and shows no name or value")]
    public void RoundTrip()
    {
        var made = SharedVariables.Encode("Acme.Tests", "stage", new Dictionary<string, string> { ["API_KEY"] = "hunter2", ["X"] = "<&>\"é" }, Passphrase);

        Check.Equal(new SharedStringHeader("Acme.Tests", "stage", 2), SharedStringHeader.Read(made), "the header");
        var read = SharedVariables.Decode(made, Passphrase);
        Check.Equal("hunter2|<&>\"é", string.Join("|", read.Variables.Values), "the values");
        Check.False(made == SharedVariables.Encode("Acme.Tests", "stage", read.Variables, Passphrase), "salted: two copies of one set do not look alike");
    }

    [Test("A wrong passphrase, an altered string and something else are told apart, and give nothing")]
    public void Refusals()
    {
        Check.Contains("wrong passphrase", Problem(FromTheExtension, "not it"), "the passphrase");

        var payload = FromTheExtension.Split('.')[1];
        var forged = SharedVariables.Encode("Other", "prod", new Dictionary<string, string>(), Passphrase).Split('.')[0] + "." + payload;
        Check.Equal("Other", SharedStringHeader.Read(forged)?.Project, "a header can be swapped");
        Check.Contains("damaged", Problem(forged, Passphrase), "but not opened: production must not get stage's");

        foreach (var bad in new[] { "", "hello", "precept-env:v1:", "precept-env:v1:abc", "precept-env:v1:abc.def", "precept-env:v2:" + FromTheExtension["precept-env:v1:".Length..] })
        {
            Check.True(SharedStringHeader.Read(bad) is null, $"'{bad}' has no header");
            Check.Contains("not a shared string", Problem(bad, Passphrase), "and is named as such");
        }

        static string Problem(string text, string passphrase)
        {
            var read = SharedVariables.Decode(text, passphrase);
            Check.Equal(0, read.Variables.Count, "nothing comes out");
            return read.Problem ?? "";
        }
    }

    [Test("The page opens a string through the dashboard, every variable secret, refused names listed")]
    public async Task OpenEndpoint()
    {
        using var folder = new TempFolder();
        await using var server = await DashboardServer.StartAsync(0, Path.Combine(folder.Path, "dashboard.json"), CancellationToken.None);
        var url = $"http://127.0.0.1:{server.Address.Port}/api/shared-string/open";
        StringContent Body(string passphrase) => new(JsonSerializer.Serialize(new SharedStringOpen(FromTheExtension, passphrase), DashboardProtocol.Json), Encoding.UTF8, "application/json");

        using (var stranger = new HttpClient())
        {
            using var refused = await stranger.PostAsync(url, Body(Passphrase));
            Check.Equal(HttpStatusCode.Unauthorized, refused.StatusCode, "no key, no answer");
        }

        using var http = DashboardTestPage.Http(server);
        async Task<VariablesImport> OpenAsync(HttpContent body)
        {
            using var answer = await http.PostAsync(url, body);
            return JsonSerializer.Deserialize<VariablesImport>(await answer.Content.ReadAsStringAsync(), DashboardProtocol.Json)!;
        }

        var read = await OpenAsync(Body(Passphrase));
        Check.Equal("API_KEY,PASSWORD", string.Join(",", read.Variables.Select(v => v.Name)), "the variables");
        Check.True(read.Variables.All(v => v.Secret), "the string does not say which are secret, so all are");
        Check.Equal("PRECEPT_ENVIRONMENT", read.Skipped.Single().Name, "the environment is the picker's");
        Check.Contains("wrong passphrase", (await OpenAsync(Body("not it"))).Problem ?? "", "said to the page");
        Check.Contains("could not be read", (await OpenAsync(new StringContent("{"))).Problem ?? "", "a broken request is an answer, not a crash");
        Check.False(File.Exists(DashboardVariables.PathBeside(Path.Combine(folder.Path, "dashboard.json"))), "and nothing is saved");
    }

    [Test("An export holds what a run on that environment gets")]
    public void Export()
    {
        const string project = "/src/Acme/Acme.Tests.csproj";
        var store = new VariableStore(null);
        store.Save(project, null, [new VariableEdit("SHARED", "all", true), new VariableEdit("BOTH", "all", false)]);
        store.Save(project, "stage", [new VariableEdit("TOKEN", "t", true), new VariableEdit("BOTH", "stage", false)]);
        var facts = new ProjectFacts("Acme.Tests", "0.16.0", "local", "default", ["local", "stage"], "/out/a.dll", ["net10.0"]);
        SharedStringAnswer Make(string? environment, string passphrase = Passphrase) => SharedStringEndpoint.Make(facts, project, environment, passphrase, store);

        var stage = Make("stage");
        Check.Equal(new SharedStringHeader("Acme.Tests", "stage", 3), SharedStringHeader.Read(stage.Text!), "for the project as the extension names it");
        var opened = SharedVariables.Decode(stage.Text!, Passphrase).Variables;
        Check.Equal("all|stage|t", $"{opened["SHARED"]}|{opened["BOTH"]}|{opened["TOKEN"]}", "a teammate has no every-environment set to go under it");

        Check.Equal(new SharedStringHeader("Acme.Tests", "", 2), SharedStringHeader.Read(Make(null).Text!), "every environment's alone");
        Check.Contains("at least 8", Make("stage", "short").Problem ?? "", "the extension's own limit");
        Check.Contains("no such environment", Make("prod").Problem ?? "", "one the project does not have");
        Check.Contains("no variables", SharedStringEndpoint.Make(facts, "/other.csproj", "stage", Passphrase, store).Problem ?? "", "nothing to share");
        Check.True(Make("prod").Text is null, "a refusal carries nothing");
    }

    [Test("The reader is told when a string was made for something else")]
    public void Mismatch()
    {
        var stage = new SharedStringHeader("Acme.Tests", "stage", 1);
        Check.True(SharedStrings.Mismatch(stage, "Acme.Tests", "stage") is null, "made for this very set");
        Check.Contains("made for the project Acme.Tests, not Other", SharedStrings.Mismatch(stage, "Other", "stage") ?? "", "another project");
        Check.Contains("made for stage, and these variables will go to local", SharedStrings.Mismatch(stage, "Acme.Tests", "local") ?? "", "another environment");
        Check.Contains("will go to every environment", SharedStrings.Mismatch(stage, "Acme.Tests", null) ?? "", "stage's secrets everywhere");
        Check.Contains("every environment will get", SharedStrings.Mismatch(stage with { Environment = "" }, "Acme.Tests", null) ?? "", "the extension's base is one configuration, not all of them");
    }

    [Test("Every answer survives the page's own serializer")]
    public void WireNames()
    {
        var json = JsonSerializer.Serialize(new SharedStringMake("id", "stage", "p"), client::Precept.Dashboard.Client.Wire.WireJson.Default.SharedStringMake);
        Check.Equal(new SharedStringMake("id", "stage", "p"), JsonSerializer.Deserialize<SharedStringMake>(json, DashboardProtocol.Json), "the page and the dashboard agree");
    }

    private sealed class TempFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("precept-shared-");

        public string Path => _folder.FullName;

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
