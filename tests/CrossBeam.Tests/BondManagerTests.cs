using CrossBeam.Core.Security;
using Xunit;

namespace CrossBeam.Tests;

public sealed class BondManagerTests
{
    private static string CreateTempBondsPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CrossBeamBonds_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "bonds.dat");
    }

    [Fact]
    public async Task CreatePairingSession_SingleUseAndExpires()
    {
        var path = CreateTempBondsPath();
        try
        {
            var mgr = new BondManager(path, new DpapiSecretProtector());
            var session = mgr.CreatePairingSession(TimeSpan.FromMinutes(5));

            var first = mgr.SubmitPairingRequest(session.Code, "Pixel 9");
            Assert.NotNull(first);

            // Single-use: second attempt with same code must fail
            var second = mgr.SubmitPairingRequest(session.Code, "Other Phone");
            Assert.Null(second);

            // Expired session must also fail
            var expired = mgr.CreatePairingSession(TimeSpan.FromMilliseconds(-10));
            Assert.Null(mgr.SubmitPairingRequest(expired.Code, "Late Phone"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public async Task ApprovePendingRequest_Issues256BitSecretAndAuthenticatesConstantTimeViaDpapi()
    {
        var path = CreateTempBondsPath();
        try
        {
            var mgr = new BondManager(path, new DpapiSecretProtector());
            var session = mgr.CreatePairingSession();
            var req = mgr.SubmitPairingRequest(session.Code, "Rahul iPhone")!;

            var approval = await mgr.ApprovePendingRequestAsync(req.RequestId);
            Assert.True(approval.Success);
            Assert.NotNull(approval.Device);
            Assert.False(string.IsNullOrWhiteSpace(approval.RawSecret));

            // Unauthenticated status polling clears plaintext secret after first pickup
            var firstStatus = mgr.GetPairRequestStatus(req.RequestId);
            Assert.Equal(approval.RawSecret, firstStatus?.IssuedSecret);
            var secondStatus = mgr.GetPairRequestStatus(req.RequestId);
            Assert.Null(secondStatus?.IssuedSecret);

            // Reload from DPAPI-encrypted disk file
            var reloaded = new BondManager(path, new DpapiSecretProtector());
            await reloaded.LoadAsync();

            var valid = reloaded.ValidateBearerToken(approval.RawSecret);
            Assert.NotNull(valid);
            Assert.Equal("Rahul iPhone", valid!.Name);

            // Tampered token must fail
            var tampered = approval.RawSecret![..^1] + (approval.RawSecret[^1] == 'A' ? 'B' : 'A');
            Assert.Null(reloaded.ValidateBearerToken(tampered));
            Assert.Null(reloaded.ValidateBearerToken(null));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public async Task ApprovePendingRequest_RejectsFourthDeviceWhenThreeBonded()
    {
        var path = CreateTempBondsPath();
        try
        {
            var mgr = new BondManager(path, new DpapiSecretProtector());
            for (int i = 1; i <= 2; i++)
            {
                var s = mgr.CreatePairingSession();
                var r = mgr.SubmitPairingRequest(s.Code, $"Phone {i}")!;
                var res = await mgr.ApprovePendingRequestAsync(r.RequestId);
                Assert.True(res.Success);
            }

            // Two pending requests submitted concurrently before slot 3 fills
            var s3 = mgr.CreatePairingSession();
            var r3 = mgr.SubmitPairingRequest(s3.Code, "Phone 3")!;
            var s4 = mgr.CreatePairingSession();
            var r4 = mgr.SubmitPairingRequest(s4.Code, "Phone 4")!;

            var res3 = await mgr.ApprovePendingRequestAsync(r3.RequestId);
            Assert.True(res3.Success);
            Assert.Equal(3, mgr.GetDevices().Count);

            // Approving the 4th pending request must fail
            var res4 = await mgr.ApprovePendingRequestAsync(r4.RequestId);
            Assert.False(res4.Success);
            Assert.Equal(3, mgr.GetDevices().Count);

            // New pairing submission while full must also be rejected
            var s5 = mgr.CreatePairingSession();
            Assert.Null(mgr.SubmitPairingRequest(s5.Code, "Phone 5"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public async Task RevokeDevice_ImmediatelyInvalidatesBearerAndUpdatesDefault()
    {
        var path = CreateTempBondsPath();
        try
        {
            var mgr = new BondManager(path, new DpapiSecretProtector());
            var s1 = mgr.CreatePairingSession();
            var a1 = await mgr.ApprovePendingRequestAsync(mgr.SubmitPairingRequest(s1.Code, "Phone 1")!.RequestId);
            var s2 = mgr.CreatePairingSession();
            var a2 = await mgr.ApprovePendingRequestAsync(mgr.SubmitPairingRequest(s2.Code, "Phone 2")!.RequestId);

            Assert.True(a1.Device!.IsDefault);
            Assert.False(a2.Device!.IsDefault);

            Assert.True(await mgr.RevokeDeviceAsync(a1.Device.Id));
            Assert.Null(mgr.ValidateBearerToken(a1.RawSecret));

            var remaining = mgr.GetDevices();
            Assert.Single(remaining);
            Assert.True(remaining[0].IsDefault);
            Assert.NotNull(mgr.ValidateBearerToken(a2.RawSecret));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
