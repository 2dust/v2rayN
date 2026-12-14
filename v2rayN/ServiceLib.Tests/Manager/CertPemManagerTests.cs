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

        var chromeRoots = LoadEmbeddedRoots(Global.ChromeRootCertFileName);
        var trustedRoot = chromeRoots[0];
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
    public async Task HttpClientHelper_CreateHandlers_KeepSystemChainPolicyAndAttachIntersectionCallback()
    {
        using var directHandler = HttpClientHelper.CreateSocketsHttpHandler(false);
        using var proxyHandler = HttpClientHelper.CreateProxySocketsHttpHandler(new WebProxy("socks5://127.0.0.1:10808"));

        await directHandler.SslOptions.CertificateChainPolicy.Should().BeNull();
        await directHandler.SslOptions.RemoteCertificateValidationCallback.Should().NotBeNull();
        await proxyHandler.SslOptions.CertificateChainPolicy.Should().BeNull();
        await proxyHandler.SslOptions.RemoteCertificateValidationCallback.Should().NotBeNull();
    }

    [Test]
    public async Task ValidateRemoteCertificate_SystemProvider_EnforcesOnlySystemPolicyErrors()
    {
        var manager = new CertPemManager();
        await manager.Init(new Config
        {
            GuiItem = new GUIItem
            {
                RootCertProvider = Global.RootCertProviders[0],
            },
        });

        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var customRoot = CreateCaCert("CN=System Only Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));
        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = CreateLeafCert("CN=intranet.example.com", "intranet.example.com", leafKey, customRoot, now.AddDays(-1), now.AddDays(10));

        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.None).Should().BeTrue();
        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.RemoteCertificateChainErrors).Should().BeFalse();
        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch).Should().BeFalse();
        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.RemoteCertificateNotAvailable).Should().BeFalse();
        await manager.ValidateRemoteCertificate(new object(), null, null, SslPolicyErrors.None).Should().BeFalse();
    }

    [Test]
    public async Task ValidateRemoteCertificate_PinnedProvider_IntersectsSystemAndPinnedTrust()
    {
        var manager = new CertPemManager();
        await manager.Init(new Config
        {
            GuiItem = new GUIItem
            {
                RootCertProvider = Global.ChromeRootProvider,
            },
        });

        var now = DateTimeOffset.UtcNow;
        using var rogueKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogueRoot = CreateCaCert("CN=Malicious System Root CA", rogueKey, null, now.AddDays(-10), now.AddDays(30));
        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogueLeaf = CreateLeafCert("CN=github.com", "github.com", leafKey, rogueRoot, now.AddDays(-1), now.AddDays(10));
        using var rogueChain = new X509Chain();
        rogueChain.ChainPolicy.ExtraStore.Add(rogueRoot);

        // OS trusted the malicious root (SslPolicyErrors.None), but pinned Chrome bundle must reject it.
        await manager.ValidateRemoteCertificate(new object(), rogueLeaf, rogueChain, SslPolicyErrors.None).Should().BeFalse();

        // Pinned Chrome root exists in bundle, but OS reported chain error (e.g., revoked/distrusted) -> must reject.
        var chromeRoots = LoadEmbeddedRoots(Global.ChromeRootCertFileName);
        var validChromeRoot = chromeRoots.Cast<X509Certificate2>()
            .First(c => c.NotBefore <= now.LocalDateTime && c.NotAfter > now.LocalDateTime);
        await manager.ValidateRemoteCertificate(new object(), validChromeRoot, null, SslPolicyErrors.RemoteCertificateChainErrors).Should().BeFalse();

        // Hostname mismatch must always be rejected for HTTP requests even if root is pinned.
        await manager.ValidateRemoteCertificate(new object(), validChromeRoot, null, SslPolicyErrors.RemoteCertificateNameMismatch).Should().BeFalse();

        // Both OS (SslPolicyErrors.None) and pinned Chrome bundle agree -> must accept.
        await manager.ValidateRemoteCertificate(new object(), validChromeRoot, null, SslPolicyErrors.None).Should().BeTrue();
    }

    [Test]
    public async Task ValidateRemoteCertificate_DynamicProviderSwitch_ReflectsUpdatedConfig()
    {
        var config = new Config
        {
            GuiItem = new GUIItem
            {
                RootCertProvider = Global.RootCertProviders[0],
            },
        };
        var manager = new CertPemManager();
        await manager.Init(config);

        var now = DateTimeOffset.UtcNow;
        using var rogueKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rogueRoot = CreateCaCert("CN=Custom System Root CA", rogueKey, null, now.AddDays(-10), now.AddDays(30));
        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = CreateLeafCert("CN=custom.example.com", "custom.example.com", leafKey, rogueRoot, now.AddDays(-1), now.AddDays(10));

        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.None).Should().BeTrue();

        config.GuiItem.RootCertProvider = Global.MozillaRootProvider;
        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.None).Should().BeFalse();

        config.GuiItem.RootCertProvider = Global.RootCertProviders[0];
        await manager.ValidateRemoteCertificate(new object(), leaf, null, SslPolicyErrors.None).Should().BeTrue();
    }

    [Test]
    public async Task ValidateServerCertificate_CrossSignedChain_AcceptsWhenPinnedRootMatchesAlternateAnchor()
    {
        var now = DateTimeOffset.UtcNow;
        using var oldSystemKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var oldSystemRoot = CreateCaCert("CN=Old System Root CA", oldSystemKey, null, now.AddDays(-30), now.AddDays(30));

        using var pinnedRootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var pinnedRoot = CreateCaCert("CN=Modern Pinned Root CA", pinnedRootKey, null, now.AddDays(-20), now.AddDays(60));
        using var crossSignedPinnedRoot = CreateCaCert("CN=Modern Pinned Root CA", pinnedRootKey, oldSystemRoot, now.AddDays(-20), now.AddDays(30));

        using var interKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var intermediate = CreateCaCert("CN=Cross-Signed Intermediate CA", interKey, pinnedRoot, now.AddDays(-5), now.AddDays(20));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = CreateLeafCert("CN=cross.example.com", "cross.example.com", leafKey, intermediate, now.AddDays(-1), now.AddDays(10));

        // Simulate OS chain terminating at Old System Root via cross-signed Modern Pinned Root.
        using var osChain = new X509Chain();
        osChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        osChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        osChain.ChainPolicy.CustomTrustStore.Add(oldSystemRoot);
        osChain.ChainPolicy.ExtraStore.Add(intermediate);
        osChain.ChainPolicy.ExtraStore.Add(crossSignedPinnedRoot);
        var osBuilt = osChain.Build(leaf);
        await osBuilt.Should().BeTrue();

        var trustedRoots = new X509Certificate2Collection { pinnedRoot };
        var (result, validatedChain) = InvokeStaticValidation(
            leaf,
            osChain,
            SslPolicyErrors.None,
            [],
            trustedRoots);

        await result.Should().BeTrue();
        await validatedChain.Should().NotBeNull();
        await validatedChain![^1].Should().BeEqualTo(CertPemManager.ExportCertToPem(pinnedRoot));
    }

    [Test]
    public async Task ValidateServerCertificate_ConcurrentValidations_DoNotCorruptTrustedRootCollection()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = CreateCaCert("CN=Concurrent Root CA", rootKey, null, now.AddDays(-10), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = CreateLeafCert("CN=concurrent.example.com", "concurrent.example.com", leafKey, root, now.AddDays(-1), now.AddDays(10));

        var trustedRoots = new X509Certificate2Collection { root };

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => InvokeStaticValidation(leaf, null, SslPolicyErrors.None, [], trustedRoots)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        foreach (var (isValid, validatedChain) in results)
        {
            await isValid.Should().BeTrue();
            await validatedChain.Should().NotBeNull();
        }
        await trustedRoots.Contains(root).Should().BeTrue();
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

    private static X509Certificate2Collection LoadEmbeddedRoots(string resourceFileName)
    {
        var pemText = EmbedUtils.GetEmbedText(resourceFileName);
        var collection = new X509Certificate2Collection();
        collection.ImportFromPem(pemText);
        return collection;
    }
}
