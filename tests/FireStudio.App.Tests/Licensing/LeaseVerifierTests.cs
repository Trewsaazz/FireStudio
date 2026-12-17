using System.IO;
using System.Text.Json.Nodes;
using FireStudio.App.Licensing;

namespace FireStudio.App.Tests.Licensing;

// The lease is the only thing the app trusts from the server, so it is checked against leases made by
// the server's own Python code (lease-fixtures.json) and against forgeries.
public sealed class LeaseVerifierTests
{
    private static readonly JsonNode Fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "lease-fixtures.json")))!;

    private static string Text(string name) => Fixture[name]!.GetValue<string>();

    private static byte[] ServerKey => Convert.FromBase64String(Text("publicKey"));

    [Fact]
    public void LicenseLease_SignedByThePythonServer_IsAccepted()
    {
        var lease = LeaseVerifier.Verify(Text("licenseLease"), ServerKey, Text("machineId"));

        Assert.NotNull(lease);
        Assert.Equal("commercial", lease.Tier);
        Assert.False(lease.IsTrial);
        Assert.Equal("Ana Test", lease.Holder);
        Assert.Equal("ACME", lease.Organization);
        Assert.Equal(DateTimeOffset.Parse("2027-12-17T10:00:00Z"), lease.LicenseExpiresAt);
        Assert.Equal(DateTimeOffset.Parse("2027-01-16T10:00:00Z"), lease.LeaseExpiresAt);
    }

    [Fact]
    public void TrialLease_SignedByThePythonServer_IsAccepted()
    {
        var lease = LeaseVerifier.Verify(Text("trialLease"), ServerKey, Text("machineId"));

        Assert.NotNull(lease);
        Assert.True(lease.IsTrial);
        Assert.Equal(DateTimeOffset.Parse("2026-12-31T10:00:00Z"), lease.LeaseExpiresAt);
    }

    [Fact]
    public void LeaseForAnotherMachine_IsRejected() =>
        Assert.Null(LeaseVerifier.Verify(Text("licenseLease"), ServerKey, new string('b', 64)));

    [Fact]
    public void LeaseSignedWithAnotherKey_IsRejected() =>
        Assert.Null(LeaseVerifier.Verify(Text("licenseLease"), new TestSigner(9).PublicKey, Text("machineId")));

    [Fact]
    public void TamperedPayload_IsRejected()
    {
        var parts = Text("licenseLease").Split('.');
        // A different payload (one character changed) with the original signature.
        var forged = (parts[0][0] == 'e' ? 'f' : 'e') + parts[0][1..] + "." + parts[1];

        Assert.Null(LeaseVerifier.Verify(forged, ServerKey, Text("machineId")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???")]
    public void DamagedTokens_AreRejected(string? token) =>
        Assert.Null(LeaseVerifier.Verify(token, ServerKey, Text("machineId")));

    [Fact]
    public void WrongSizedPublicKey_IsRejected_NotThrown() =>
        Assert.Null(LeaseVerifier.Verify(Text("licenseLease"), new byte[5], Text("machineId")));
}
