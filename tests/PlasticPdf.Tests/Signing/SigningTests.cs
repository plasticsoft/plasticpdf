using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PlasticPdf.Signing;
using PlasticPdf.Tests.Forms;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Tests.Signing;

public sealed class SigningTests
{
    private const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";
    private const string SigningTimeOid = "1.2.840.113549.1.9.5";
    private const string TimestampTokenOid = "1.2.840.113549.1.9.16.2.14";
    private const string ECDsaWithSha256Oid = "1.2.840.10045.4.3.2";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_WritesAPadesSignatureOverTheWholeFile()
    {
        var original = TestDocuments.WithPages(2);

        var signed = await SignAsync(original, new PdfSignature(TestCertificates.Signer) { Reason = "Approved", Location = "Berlin" });

        Assert.Equal(original, signed.Take(original.Length).ToArray());
        var signature = Assert.Single(ReadSignatures(signed));
        Assert.Equal(0, signature.ByteRange[0]);
        Assert.Equal(signed.Length, signature.ByteRange[2] + signature.ByteRange[3]);
        Assert.Equal((byte)'<', signed[signature.ByteRange[1]]);
        Assert.Equal((byte)'>', signed[signature.ByteRange[2] - 1]);

        signature.Cms.CheckSignature(verifySignatureOnly: true);
        var signer = Assert.Single(signature.Cms.SignerInfos.Cast<SignerInfo>());
        Assert.Equal(TestCertificates.Signer.Thumbprint, signer.Certificate!.Thumbprint);
        Assert.Equal("2.16.840.1.101.3.4.2.1", signer.DigestAlgorithm.Value);
        Assert.Contains(signer.SignedAttributes.Cast<CryptographicAttributeObject>(), x => x.Oid.Value == SigningCertificateV2Oid);
        Assert.DoesNotContain(signer.SignedAttributes.Cast<CryptographicAttributeObject>(), x => x.Oid.Value == SigningTimeOid);

        Assert.Contains("/SubFilter /ETSI.CAdES.detached", signature.Dictionary);
        Assert.Contains("/Filter /Adobe.PPKLite", signature.Dictionary);
        Assert.Contains("/Reason (Approved)", signature.Dictionary);
        Assert.Contains("/Location (Berlin)", signature.Dictionary);
        Assert.Contains("/Name (PlasticPdf Test Signer)", signature.Dictionary);
    }

    [Fact]
    public async Task Sign_SigningCertificateAttributeHashesTheSignersCertificate()
    {
        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer));

        var signer = ReadSignatures(signed).Single().Cms.SignerInfos[0];
        var attribute = signer.SignedAttributes.Cast<CryptographicAttributeObject>().Single(x => x.Oid.Value == SigningCertificateV2Oid);

        // SigningCertificateV2 ::= SEQUENCE { certs SEQUENCE OF ESSCertIDv2 } with ESSCertIDv2 ::= SEQUENCE { certHash, issuerSerial }
        var reader = new AsnReader(attribute.Values[0].RawData, AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence();
        var hash = reader.ReadOctetString();
        using var sha256 = SHA256.Create();
        Assert.Equal(sha256.ComputeHash(TestCertificates.Signer.RawData), hash);
        Assert.True(reader.HasData, "The issuer and serial number are missing.");
    }

    [Fact]
    public async Task Sign_Pkcs7_UsesTheAdobeSubFilterAndTheSigningTimeAttribute()
    {
        var time = new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.FromHours(1));

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer)
        {
            Format = SignatureFormat.Pkcs7,
            SigningTime = time,
            HashAlgorithm = HashAlgorithmName.SHA512,
        });

        var signature = ReadSignatures(signed).Single();
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        var signer = signature.Cms.SignerInfos[0];
        Assert.Equal("2.16.840.1.101.3.4.2.3", signer.DigestAlgorithm.Value);
        var signingTime = signer.SignedAttributes.Cast<CryptographicAttributeObject>().Single(x => x.Oid.Value == SigningTimeOid);
        Assert.Equal(time.UtcDateTime, new Pkcs9SigningTime(signingTime.Values[0].RawData).SigningTime);
        Assert.Contains("/SubFilter /adbe.pkcs7.detached", signature.Dictionary);
        Assert.Contains("/M (D:20261210093000+01'00')", signature.Dictionary);
    }

    [Fact]
    public async Task Sign_EmbedsTheAdditionalCertificates()
    {
        var (root, signerCertificate) = TestCertificates.Chain;
        var signature = new PdfSignature(signerCertificate);
        signature.AdditionalCertificates.Add(root);

        var signed = await SignAsync(TestDocuments.WithPages(1), signature);

        var cms = ReadSignatures(signed).Single().Cms;
        cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(
            new[] { root.Thumbprint, signerCertificate.Thumbprint }.OrderBy(x => x),
            cms.Certificates.Cast<X509Certificate2>().Select(x => x.Thumbprint).OrderBy(x => x));
    }

    [Fact]
    public async Task Sign_TwiceKeepsTheFirstSignatureValid()
    {
        var once = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer) { Reason = "First" });
        var twice = await SignAsync(once, new PdfSignature(TestCertificates.Chain.Signer) { Reason = "Second" });

        var signatures = ReadSignatures(twice);
        Assert.Equal(2, signatures.Count);
        foreach (var signature in signatures)
        {
            signature.Cms.CheckSignature(verifySignatureOnly: true);
        }

        Assert.Equal(once.Length, signatures[0].ByteRange[2] + signatures[0].ByteRange[3]);
        Assert.Equal(twice.Length, signatures[1].ByteRange[2] + signatures[1].ByteRange[3]);

        using var document = PdfDocument.Open(twice);
        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(new[] { "Signature1", "Signature2" }, form.Fields.Select(x => x.Information.PartialName).ToArray());
        Assert.All(form.Fields, x => Assert.IsType<AcroSignatureField>(x));
        Assert.Equal(SignatureFlags.SignaturesExist | SignatureFlags.AppendOnly, form.SignatureFlags);
    }

    [Fact]
    public async Task Sign_TogetherWithOtherChangesCoversThem()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);
        editor.AddWatermark("SIGNED COPY");
        editor.Sign(new PdfSignature(TestCertificates.Signer));

        var signed = await editor.BuildAsync(Token);

        ReadSignatures(signed).Single().Cms.CheckSignature(verifySignatureOnly: true);
        using var result = PdfDocument.Open(signed);
        Assert.Contains("SIGNED COPY", result.GetPage(1, Token).Text);
    }

    [Fact]
    public async Task Sign_DetectsChangedBytes()
    {
        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer));
        var text = Encoding.ASCII.GetString(signed);
        var index = text.IndexOf("/MediaBox", StringComparison.Ordinal);
        Assert.True(index > 0);
        signed[index + 1] = (byte)'m';

        var signature = ReadSignatures(signed).Single();

        Assert.ThrowsAny<CryptographicException>(() => signature.Cms.CheckSignature(verifySignatureOnly: true));
    }

    [Fact]
    public async Task Sign_InvisibleByDefault_HasAnEmptyWidgetOnTheFirstPage()
    {
        var signed = await SignAsync(TestDocuments.WithPages(2), new PdfSignature(TestCertificates.Signer));

        using var document = PdfDocument.Open(signed);
        Assert.True(document.TryGetForm(out var form));
        var field = Assert.Single(form.Fields);
        Assert.Equal(1, field.PageNumber);
        var rectangle = field.Dictionary.Data["Rect"] as ArrayToken;
        Assert.All(rectangle!.Data, x => Assert.Equal(0, ((NumericToken)x).Double));
    }

    [Fact]
    public async Task Sign_Visible_ShowsTheTextInTheArea()
    {
        var signed = await SignAsync(TestDocuments.WithPages(2), new PdfSignature(TestCertificates.Signer)
        {
            PageNumber = 2,
            Area = new PdfRectangle(350, 50, 550, 110),
            Reason = "Approved",
        });

        using var document = PdfDocument.Open(signed);
        Assert.True(document.TryGetForm(out var form));
        var field = Assert.Single(form.Fields);
        Assert.Equal(2, field.PageNumber);
        Assert.Equal(new[] { 350.0, 50, 550, 110 }, Rectangle(field));

        var appearance = Appearance(document, field);
        Assert.Contains(Hex("Digitally signed by PlasticPdf Test Signer") + " Tj", appearance);
        Assert.Contains(Hex("Reason: Approved") + " Tj", appearance);
    }

    [Fact]
    public async Task Sign_VisibleOnAPageThatInheritsItsCropBox_UsesTheCoordinatesOfPdfPig()
    {
        var input = TestDocuments.WithInheritedCropBox(TestDocuments.WithPages(1), new PdfRectangle(100, 100, 500, 700));
        PdfRectangle crop;
        using (var original = PdfDocument.Open(input))
        {
            // The media box as long as PdfPig does not inherit the crop box, the crop box once it does.
            crop = original.GetPage(1, Token).CropBox.Bounds;
        }

        var signed = await SignAsync(input, new PdfSignature(TestCertificates.Signer) { Area = new PdfRectangle(50, 40, 250, 100) });

        using var document = PdfDocument.Open(signed);
        Assert.True(document.TryGetForm(out var form));
        var field = Assert.Single(form.Fields);
        Assert.Equal(new[] { crop.Left + 50, crop.Bottom + 40, crop.Left + 250, crop.Bottom + 100 }, Rectangle(field));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task Sign_VisibleOnARotatedPage_IsWhereTheAreaIsShownAndTurnedUpright(int rotation)
    {
        byte[] rotated;
        using (var original = PdfDocument.Open(TestDocuments.WithPages(1)))
        {
            var editor = new PdfEditor(original);
            editor.SetPageRotation(1, rotation);
            rotated = editor.Build();
        }

        // 200 x 60 points, 50 points from the left and 40 from the bottom of the page as shown.
        var signed = await SignAsync(rotated, new PdfSignature(TestCertificates.Signer) { Area = new PdfRectangle(50, 40, 250, 100) });

        using var document = PdfDocument.Open(signed);
        Assert.True(document.TryGetForm(out var form));
        var field = Assert.Single(form.Fields);
        var expected = rotation switch
        {
            90 => new[] { 595.0 - 100, 50, 595 - 40, 250 },
            180 => new[] { 595.0 - 250, 842 - 100, 595 - 50, 842 - 40 },
            _ => new[] { 40.0, 842 - 250, 100, 842 - 50 },
        };
        Assert.Equal(expected, Rectangle(field));

        var stream = AppearanceStream(document, field);
        Assert.Equal(new[] { 0.0, 0, 200, 60 }, Numbers(stream.StreamDictionary.Data["BBox"]));
        var matrix = Numbers(stream.StreamDictionary.Data["Matrix"]);
        var expectedMatrix = rotation switch
        {
            90 => new[] { 0.0, 1, -1, 0, 0, 0 },
            180 => new[] { -1.0, 0, 0, -1, 0, 0 },
            _ => new[] { 0.0, -1, 1, 0, 0, 0 },
        };
        Assert.Equal(expectedMatrix, matrix);
    }

    [Theory]
    [InlineData(0, 90)]
    [InlineData(0, 180)]
    [InlineData(0, 270)]
    [InlineData(90, 0)]
    [InlineData(90, 180)]
    [InlineData(270, 90)]
    public async Task Sign_VisibleOnAPageRotatedInTheSameEdit_FillsTheAreaUpright(int before, int after)
    {
        byte[] input;
        using (var original = PdfDocument.Open(TestDocuments.WithPages(1)))
        {
            var rotate = new PdfEditor(original);
            rotate.SetPageRotation(1, before);
            input = rotate.Build();
        }

        using var opened = PdfDocument.Open(input);
        var editor = new PdfEditor(opened);
        editor.SetPageRotation(1, after);
        editor.Sign(new PdfSignature(TestCertificates.Signer) { Area = new PdfRectangle(50, 40, 250, 100) });

        using var document = PdfDocument.Open(await editor.BuildAsync(Token));
        Assert.True(document.TryGetForm(out var form));
        var field = Assert.Single(form.Fields);

        // The area is one of the page as it was opened.
        var rectangle = Rectangle(field);
        var (width, height) = (rectangle[2] - rectangle[0], rectangle[3] - rectangle[1]);
        Assert.Equal(before is 0 or 180 ? (200.0, 60.0) : (60.0, 200.0), (width, height));

        // The text is upright on the page as it is now. Viewers scale the turned box of the appearance to the rectangle,
        // so both need the same size.
        var stream = AppearanceStream(document, field);
        var matrix = Numbers(stream.StreamDictionary.Data["Matrix"]);
        var expectedMatrix = after switch
        {
            90 => new[] { 0.0, 1, -1, 0, 0, 0 },
            180 => new[] { -1.0, 0, 0, -1, 0, 0 },
            270 => new[] { 0.0, -1, 1, 0, 0, 0 },
            _ => new[] { 1.0, 0, 0, 1, 0, 0 },
        };
        Assert.Equal(expectedMatrix, matrix);
        var box = Numbers(stream.StreamDictionary.Data["BBox"]);
        Assert.Equal((width, height), (Math.Abs(matrix[0] * box[2]) + Math.Abs(matrix[2] * box[3]), Math.Abs(matrix[1] * box[2]) + Math.Abs(matrix[3] * box[3])));
    }

    [Theory]
    [InlineData(SignatureFormat.Pades, SignatureFormat.Pkcs7, "ETSI.CAdES.detached", SigningCertificateV2Oid, SigningTimeOid)]
    [InlineData(SignatureFormat.Pkcs7, SignatureFormat.Pades, "adbe.pkcs7.detached", SigningTimeOid, SigningCertificateV2Oid)]
    public async Task Sign_KeepsTheFormatItWasCalledWith(SignatureFormat format, SignatureFormat later, string subFilter, string expectedOid, string otherOid)
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);
        var signature = new PdfSignature(TestCertificates.Signer) { Format = format };
        editor.Sign(signature);
        signature.Format = later;

        var signed = Assert.Single(ReadSignatures(await editor.BuildAsync(Token)));

        Assert.Contains("/SubFilter /" + subFilter, signed.Dictionary);
        var attributes = signed.Cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Select(x => x.Oid.Value).ToList();
        Assert.Contains(expectedOid, attributes);
        Assert.DoesNotContain(otherOid, attributes);
    }

    [Fact]
    public async Task Sign_AfterFlatteningTheForm_IsValid()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.FlattenForm();
        editor.Sign(new PdfSignature(TestCertificates.Signer));

        var signature = Assert.Single(ReadSignatures(await editor.BuildAsync(Token)));
        signature.Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Fact]
    public void FlattenForm_AfterSigning_IsRefused()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.Sign(new PdfSignature(TestCertificates.Signer));

        Assert.Throws<InvalidOperationException>(() => editor.FlattenForm());
    }

    [Fact]
    public async Task Sign_RejectsATakenFieldName()
    {
        using var document = PdfDocument.Open(await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer)));
        var editor = new PdfEditor(document);

        Assert.Throws<InvalidOperationException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "Signature1" }));
    }

    [Fact]
    public void Sign_RejectsASecondSignatureInTheSameEdit()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);
        editor.Sign(new PdfSignature(TestCertificates.Signer));

        Assert.Throws<InvalidOperationException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer)));
    }

    [Theory]
    [InlineData("SHA256", ECDsaWithSha256Oid)]
    [InlineData("SHA384", "1.2.840.10045.4.3.3")]
    [InlineData("SHA512", "1.2.840.10045.4.3.4")]
    public async Task Sign_WithAnECDsaCertificate_NamesTheAlgorithmWithItsHash(string hashAlgorithm, string expectedOid)
    {
        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.ECDsaSigner)
        {
            HashAlgorithm = new HashAlgorithmName(hashAlgorithm),
        });

        var cms = ReadSignatures(signed).Single().Cms;
        cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(expectedOid, cms.SignerInfos[0].SignatureAlgorithm.Value);
        Assert.Equal(TestCertificates.ECDsaSigner.Thumbprint, cms.SignerInfos[0].Certificate!.Thumbprint);
    }

    [Fact]
    public void PdfSignature_RejectsACertificateWithoutPrivateKey()
    {
        using var publicOnly = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);

        Assert.Throws<ArgumentException>(() => new PdfSignature(publicOnly));
    }

    [Fact]
    public void PdfSignature_RejectsKeysThatCannotSign()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var keyExchange = ECDiffieHellman.Create();

        Assert.Throws<ArgumentException>(() => new PdfSignature(certificate, keyExchange));
        Assert.Throws<ArgumentNullException>(() => new PdfSignature(certificate, null!));
    }

    [Fact]
    public void PdfSignature_RejectsCertificatesThatAreNotForTheKindOfKey()
    {
        using var keyAgreement = TestCertificates.CreateForKeyAgreement();
        using var rsaKey = TestCertificates.Signer.GetRSAPrivateKey()!;
        using var ecdsaKey = TestCertificates.ECDsaSigner.GetECDsaPrivateKey()!;

        Assert.Throws<ArgumentException>(() => new PdfSignature(TestCertificates.ECDsaSigner, rsaKey));
        Assert.Throws<ArgumentException>(() => new PdfSignature(TestCertificates.Signer, ecdsaKey));
        Assert.Throws<ArgumentException>(() => new PdfSignature(keyAgreement, ecdsaKey));
    }

    [Fact]
    public void Build_WithoutAsync_SignsToo()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);
        editor.Sign(new PdfSignature(TestCertificates.Signer));

        var signed = editor.Build();

        ReadSignatures(signed).Single().Cms.CheckSignature(verifySignatureOnly: true);
    }

#if NETFRAMEWORK
    [Fact]
    public void Sign_WithTimestampServer_IsNotSupportedOnNetFramework()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Throws<PlatformNotSupportedException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { TimestampServer = new Uri("http://127.0.0.1/") }));
    }

    [Fact]
    public void Sign_WithASeparateKey_IsNotSupportedOnNetFramework()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var key = TestCertificates.Signer.GetRSAPrivateKey()!;
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Throws<PlatformNotSupportedException>(() => editor.Sign(new PdfSignature(certificate, key)));
    }
#else
    [Theory]
    [InlineData(SignatureFormat.Pades, "SHA256")]
    [InlineData(SignatureFormat.Pkcs7, "SHA512")]
    public async Task Sign_WithASeparateRsaKey_AsksItOnceForTheSignature(SignatureFormat format, string hashAlgorithm)
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var key = new RemoteRsa(TestCertificates.Signer.GetRSAPrivateKey()!);

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key)
        {
            Format = format,
            HashAlgorithm = new HashAlgorithmName(hashAlgorithm),
        });

        Assert.Equal(1, key.SignatureCount);
        var signature = ReadSignatures(signed).Single();
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(certificate.Thumbprint, signature.Cms.SignerInfos[0].Certificate!.Thumbprint);
        Assert.Contains("/Name (PlasticPdf Test Signer)", signature.Dictionary);
    }

    [Fact]
    public async Task Sign_WithASeparateECDsaKey_AsksItOnceForTheSignature()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.ECDsaSigner);
        using var key = new RemoteECDsa(TestCertificates.ECDsaSigner.GetECDsaPrivateKey()!);

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key));

        Assert.Equal(1, key.SignatureCount);
        var cms = ReadSignatures(signed).Single().Cms;
        cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(ECDsaWithSha256Oid, cms.SignerInfos[0].SignatureAlgorithm.Value);
    }

    [Fact]
    public async Task Sign_WithTheKeyOfAnotherCertificate_SaysSo()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var key = new RemoteRsa(TestCertificates.Chain.Signer.GetRSAPrivateKey()!);

        var exception = await Assert.ThrowsAsync<CryptographicException>(
            () => SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key)));

        Assert.Contains("the key belongs to the certificate", exception.Message);
        Assert.Contains(exception.InnerException!.Message, exception.Message);
    }

    [Fact]
    public async Task Sign_WithAnECDsaKeyThatReturnsDer_ReportsTheInvalidSignature()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.ECDsaSigner);
        using var key = new RemoteECDsa(TestCertificates.ECDsaSigner.GetECDsaPrivateKey()!) { ReturnsDer = true };

        await Assert.ThrowsAsync<CryptographicException>(() => SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key)));
    }

    [Fact]
    public async Task Sign_WithTheECDsaKeyOfAnotherCertificateAndOfUnknownSize_SaysSo()
    {
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.ECDsaSigner);
        using var key = new RemoteECDsa(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { ReportsSize = false };

        var exception = await Assert.ThrowsAsync<CryptographicException>(
            () => SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key)));

        Assert.Contains("the key belongs to the certificate", exception.Message);
    }

    [Fact]
    public async Task Sign_WhenTheKeyFailsWithAnErrorCode_PassesTheErrorOn()
    {
        const int CancelledByTheUser = unchecked((int)0x8010006E);
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var key = new RemoteRsa(TestCertificates.Signer.GetRSAPrivateKey()!) { Error = new CryptographicException(CancelledByTheUser) };

        var exception = await Assert.ThrowsAsync<CryptographicException>(
            () => SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key)));

        Assert.Same(key.Error, exception);
    }

    [Fact]
    public async Task Sign_WithASeparateKeyAndALargeTimestamp_SignsAgainWithTheSameKey()
    {
        using var server = new TestTimestampServer(extraCertificates: 20);
        using var certificate = TestCertificates.WithoutPrivateKey(TestCertificates.Signer);
        using var key = new RemoteRsa(TestCertificates.Signer.GetRSAPrivateKey()!);

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(certificate, key) { TimestampServer = server.Url });

        Assert.Equal(2, key.SignatureCount);
        ReadSignatures(signed).Single().Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Fact]
    public async Task Sign_WithTimestampServer_AddsASignatureTimestamp()
    {
        using var server = new TestTimestampServer();

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer) { TimestampServer = server.Url });

        var signer = ReadSignatures(signed).Single().Cms.SignerInfos[0];
        var attribute = signer.UnsignedAttributes.Cast<CryptographicAttributeObject>().Single(x => x.Oid.Value == TimestampTokenOid);
        Assert.True(Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out var token, out _));
        Assert.True(token!.VerifySignatureForSignerInfo(signer, out var authority));
        Assert.Equal(server.Authority.Thumbprint, authority!.Thumbprint);
    }

    [Fact]
    public async Task Sign_WithALargeTimestamp_WritesTheUpdateAgainWithMoreRoom()
    {
        using var server = new TestTimestampServer(extraCertificates: 20);

        var signed = await SignAsync(TestDocuments.WithPages(1), new PdfSignature(TestCertificates.Signer) { TimestampServer = server.Url });

        Assert.Equal(2, server.RequestCount);
        var signature = ReadSignatures(signed).Single();
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        Assert.Contains(signature.Cms.SignerInfos[0].UnsignedAttributes.Cast<CryptographicAttributeObject>(), x => x.Oid.Value == TimestampTokenOid);
    }
#endif

    [Fact]
    public async Task Sign_APdfADocument_InvisiblyKeepsItVisiblyNeedsPermission()
    {
        var pdfA = TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(3, "B"));

        var invisible = await SignAsync(pdfA, new PdfSignature(TestCertificates.Signer));
        ReadSignatures(invisible).Single().Cms.CheckSignature(verifySignatureOnly: true);

        using var document = PdfDocument.Open(pdfA);
        var editor = new PdfEditor(document);
        var visible = new PdfSignature(TestCertificates.Signer) { Area = new PdfRectangle(50, 50, 250, 110) };
        var exception = Assert.Throws<InvalidOperationException>(() => editor.Sign(visible));
        Assert.Contains("PDF/A-3b", exception.Message);

        editor.AllowPdfAViolations = true;
        editor.Sign(visible);
        ReadSignatures(await editor.BuildAsync(Token)).Single().Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Fact]
    public void ToPdfDate_WritesTheOffset()
    {
        Assert.Equal("D:20261210093000+01'00'", PendingSignature.ToPdfDate(new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.FromHours(1))));
        Assert.Equal("D:20260101000000-05'30'", PendingSignature.ToPdfDate(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(-330))));
    }

    private static async Task<byte[]> SignAsync(byte[] input, PdfSignature signature)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        editor.Sign(signature);
        return await editor.BuildAsync(Token);
    }

    private sealed record SignatureInDocument(long[] ByteRange, SignedCms Cms, string Dictionary);

    /// <summary>Reads every signature from the raw bytes: byte range, CMS over it, and the dictionary's text.</summary>
    private static IReadOnlyList<SignatureInDocument> ReadSignatures(byte[] pdf)
    {
        var text = Encoding.GetEncoding("ISO-8859-1").GetString(pdf);
        var result = new List<SignatureInDocument>();
        foreach (Match match in Regex.Matches(text, @"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]"))
        {
            var range = Enumerable.Range(1, 4).Select(i => long.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            var hex = text.Substring((int)range[1] + 1, (int)(range[2] - range[1] - 2));
            var contents = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var consumed);

            var signedBytes = new byte[range[1] + range[3]];
            Buffer.BlockCopy(pdf, 0, signedBytes, 0, (int)range[1]);
            Buffer.BlockCopy(pdf, (int)range[2], signedBytes, (int)range[1], (int)range[3]);

            var cms = new SignedCms(new ContentInfo(signedBytes), detached: true);
            cms.Decode(contents.AsSpan(0, consumed).ToArray());

            var start = text.LastIndexOf("obj", match.Index, StringComparison.Ordinal);
            var end = text.IndexOf("endobj", match.Index, StringComparison.Ordinal);
            result.Add(new SignatureInDocument(range, cms, text.Substring(start, end - start)));
        }

        return result;
    }

    private static string Hex(string text) => "<" + string.Concat(Encoding.ASCII.GetBytes(text).Select(x => x.ToString("X2", CultureInfo.InvariantCulture))) + ">";

    private static double[] Rectangle(AcroFieldBase field) => Numbers(field.Dictionary.Data["Rect"]);

    private static double[] Numbers(IToken token) => ((ArrayToken)token).Data.Select(x => Math.Round(((NumericToken)x).Double, 3)).ToArray();

    private static StreamToken AppearanceStream(PdfDocument document, AcroFieldBase field)
    {
        var appearances = (DictionaryToken)field.Dictionary.Data["AP"];
        var reference = (IndirectReferenceToken)appearances.Data["N"];
        return (StreamToken)document.Structure.GetObject(reference.Data).Data;
    }

    private static string Appearance(PdfDocument document, AcroFieldBase field)
    {
        var stream = AppearanceStream(document, field);
        return Encoding.ASCII.GetString(stream.Decode(document.Structure.FilterProvider).ToArray());
    }
}
