using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace ServiceLib.Tests.Manager;

public class CertPemManagerTests
{
    [Test]
    public async Task ValidateServerCertificate_RemoteCertificateChainErrors_ReturnsFalse()
    {
        var manager = new CertPemManager();
        await manager.Init(new Config
        {
            GuiItem = new GUIItem
            {
                RootCertProvider = Global.ChromeRootProvider,
            },
        });

        var policy = manager.BuildCertificateChainPolicy()!;
        var trustedRoot = policy.CustomTrustStore[0];
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
        chain.Build(trustedRoot);

        var (result, validatedChain) = InvokeInstanceValidation(
            manager,
            trustedRoot,
            chain,
            SslPolicyErrors.RemoteCertificateChainErrors,
            []);

        await result.Should().BeFalse();
        await validatedChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_ValidPinnedChainWithIntermediate_ReturnsTrueAndExportsFullChain()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));

        using var interKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intermediate = CreateCaCert("CN=Test Intermediate CA", interKey, root, now.AddDays(-5), now.AddDays(20));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = CreateLeafCert("CN=proxy.example.com", "proxy.example.com", leafKey, intermediate, now.AddDays(-1), now.AddDays(10));

        using var inputChain = new X509Chain();
        inputChain.ChainPolicy.ExtraStore.Add(intermediate);
        var trustedRoots = new X509Certificate2Collection { root };

        var (result, validatedChain) = InvokeStaticValidation(
            leaf,
            inputChain,
            SslPolicyErrors.None,
            [],
            trustedRoots);

        await result.Should().BeTrue();
        await validatedChain.Should().NotBeNull();
        await validatedChain!.Count.Should().BeEqualTo(3);
        await validatedChain[0].Should().BeEqualTo(CertPemManager.ExportCertToPem(leaf));
        await validatedChain[1].Should().BeEqualTo(CertPemManager.ExportCertToPem(intermediate));
        await validatedChain[2].Should().BeEqualTo(CertPemManager.ExportCertToPem(root));
    }

    [Test]
    public async Task ValidateServerCertificate_ExpiredLeafSignedByTrustedRoot_ReturnsFalse()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-30), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var expiredLeaf = CreateLeafCert("CN=expired.example.com", "expired.example.com", leafKey, root, now.AddDays(-10), now.AddDays(-1));

        using var inputChain = new X509Chain();
        inputChain.ChainPolicy.ExtraStore.Add(root);
        var trustedRoots = new X509Certificate2Collection { root };

        var (noneResult, noneChain) = InvokeStaticValidation(
            expiredLeaf,
            inputChain,
            SslPolicyErrors.None,
            [],
            trustedRoots);
        var (chainErrorResult, errorChain) = InvokeStaticValidation(
            expiredLeaf,
            inputChain,
            SslPolicyErrors.RemoteCertificateChainErrors,
            [],
            trustedRoots);

        await noneResult.Should().BeFalse();
        await noneChain.Should().BeNull();
        await chainErrorResult.Should().BeFalse();
        await errorChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_NotYetValidLeafSignedByTrustedRoot_ReturnsFalse()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var futureLeaf = CreateLeafCert("CN=future.example.com", "future.example.com", leafKey, root, now.AddDays(2), now.AddDays(10));

        var trustedRoots = new X509Certificate2Collection { root };

        var (result, validatedChain) = InvokeStaticValidation(
            futureLeaf,
            null,
            SslPolicyErrors.None,
            [],
            trustedRoots);

        await result.Should().BeFalse();
        await validatedChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_TamperedSignatureLeaf_ReturnsFalse()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var validLeaf = CreateLeafCert("CN=tampered.example.com", "tampered.example.com", leafKey, root, now.AddDays(-1), now.AddDays(10));

        var raw = validLeaf.RawData.ToArray();
        raw[^1] ^= 0xFF;
        using var tamperedLeaf = X509CertificateLoader.LoadCertificate(raw);

        var trustedRoots = new X509Certificate2Collection { root };

        var (result, validatedChain) = InvokeStaticValidation(
            tamperedLeaf,
            null,
            SslPolicyErrors.None,
            [],
            trustedRoots);

        await result.Should().BeFalse();
        await validatedChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_UntrustedRoot_ReturnsFalse()
    {
        var now = DateTimeOffset.UtcNow;
        using var trustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var trustedRoot = CreateCaCert("CN=Trusted Root CA", trustedKey, null, now.AddDays(-10), now.AddDays(30));

        using var rogueKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogueRoot = CreateCaCert("CN=Rogue Root CA", rogueKey, null, now.AddDays(-10), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogueLeaf = CreateLeafCert("CN=rogue.example.com", "rogue.example.com", leafKey, rogueRoot, now.AddDays(-1), now.AddDays(10));

        using var inputChain = new X509Chain();
        inputChain.ChainPolicy.ExtraStore.Add(rogueRoot);
        var trustedRoots = new X509Certificate2Collection { trustedRoot };

        var (result, validatedChain) = InvokeStaticValidation(
            rogueLeaf,
            inputChain,
            SslPolicyErrors.None,
            [],
            trustedRoots);

        await result.Should().BeFalse();
        await validatedChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_NameMismatch_RequiresValidChainAndMatchingSan()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-30), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var validLeaf = CreateLeafCert("CN=alt.example.com", "alt.example.com", leafKey, root, now.AddDays(-1), now.AddDays(10));
        using var expiredLeaf = CreateLeafCert("CN=alt.example.com", "alt.example.com", leafKey, root, now.AddDays(-10), now.AddDays(-1));

        var trustedRoots = new X509Certificate2Collection { root };

        var (noVerifyList, _) = InvokeStaticValidation(validLeaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, [], trustedRoots);
        var (wrongName, _) = InvokeStaticValidation(validLeaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, ["other.example.com"], trustedRoots);
        var (matchingSan, validChain) = InvokeStaticValidation(validLeaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, ["ALT.EXAMPLE.COM"], trustedRoots);
        var (expiredMatchingSan, expiredChain) = InvokeStaticValidation(expiredLeaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, ["alt.example.com"], trustedRoots);

        await noVerifyList.Should().BeFalse();
        await wrongName.Should().BeFalse();
        await matchingSan.Should().BeTrue();
        await validChain.Should().NotBeNull();
        await expiredMatchingSan.Should().BeFalse();
        await expiredChain.Should().BeNull();
    }

    [Test]
    public async Task ValidateServerCertificate_NullOrUnavailableCertificate_ReturnsFalse()
    {
        var trustedRoots = new X509Certificate2Collection();

        var (nullResult, _) = InvokeStaticValidation(null, null, SslPolicyErrors.None, [], trustedRoots);
        await nullResult.Should().BeFalse();

        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Test Pinned Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));
        trustedRoots.Add(root);

        var (unavailableResult, _) = InvokeStaticValidation(root, null, SslPolicyErrors.RemoteCertificateNotAvailable, [], trustedRoots);
        await unavailableResult.Should().BeFalse();
    }

    private static (bool IsValid, List<string>? ValidatedChain) InvokeInstanceValidation(
        CertPemManager manager,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        List<string> verifyPeerCertByName)
    {
        var method = typeof(CertPemManager).GetMethod("ValidateServerCertificate", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var args = new object?[] { null, certificate, chain, sslPolicyErrors, verifyPeerCertByName, null };
        var result = (bool)method.Invoke(manager, args)!;
        return (result, (List<string>?)args[5]);
    }

    private static (bool IsValid, List<string>? ValidatedChain) InvokeStaticValidation(
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        List<string> verifyPeerCertByName,
        X509Certificate2Collection trustedRoots)
    {
        var method = typeof(CertPemManager).GetMethod("ValidateServerCertificateWithTrustedRoots", BindingFlags.Static | BindingFlags.NonPublic)!;
        var args = new object?[] { certificate, chain, sslPolicyErrors, verifyPeerCertByName, trustedRoots, null };
        var result = (bool)method.Invoke(null, args)!;
        return (result, (List<string>?)args[5]);
    }

    private static X509Certificate2 CreateCaCert(
        string subjectName,
        ECDsa key,
        X509Certificate2? issuer,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        var request = new CertificateRequest(subjectName, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        if (issuer == null)
        {
            return request.CreateSelfSigned(notBefore, notAfter);
        }

        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        using var cert = request.Create(issuer, notBefore, notAfter, serial);
        return cert.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 CreateLeafCert(
        string subjectName,
        string dnsName,
        ECDsa key,
        X509Certificate2 issuer,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        var request = new CertificateRequest(subjectName, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName(dnsName);
        request.CertificateExtensions.Add(sanBuilder.Build());

        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        return request.Create(issuer, notBefore, notAfter, serial);
    }
}
