using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Passkeys;
using PNMTD.Lib.Helper;

namespace PNMTD.Tests.Auth;

/// <summary>The rule of docs/more-features-2-plan.md §3.2: the four modes, reduced to what a user has set up.</summary>
[TestClass]
public sealed class SignInPolicyTests
{
    private const SignInFactor P = SignInFactor.Password;
    private const SignInFactor O = SignInFactor.Otp;
    private const SignInFactor K = SignInFactor.Passkey;

    private static readonly UserFactors Neither = new(false, false, false);
    private static readonly UserFactors OtpOnly = new(true, false, false);
    private static readonly UserFactors KeyOnly = new(false, true, true);
    private static readonly UserFactors Both = new(true, true, true);

    /// <summary>The table of §3.2, cell by cell: what completes a sign-in.</summary>
    [TestMethod]
    public void TheAlternativesAreThePlansTable()
    {
        void Is(SignInFactors mode, UserFactors user, params SignInFactor[] expected) =>
            CollectionAssert.AreEquivalent(expected, SignInPolicy.For(mode, user).ToList(), $"{mode} {user}");

        Is(SignInFactors.PasswordAndOtpAndPasskey, Neither, P);
        Is(SignInFactors.PasswordAndOtpAndPasskey, OtpOnly, P | O);
        Is(SignInFactors.PasswordAndOtpAndPasskey, KeyOnly, P | K);
        Is(SignInFactors.PasswordAndOtpAndPasskey, Both, P | O | K);

        Is(SignInFactors.PasswordAndOtpOrPasskey, Neither, P);
        Is(SignInFactors.PasswordAndOtpOrPasskey, OtpOnly, P | O);
        Is(SignInFactors.PasswordAndOtpOrPasskey, KeyOnly, P | K);
        Is(SignInFactors.PasswordAndOtpOrPasskey, Both, P | O, P | K);

        Is(SignInFactors.PasskeyAndOtp, Neither, P);
        Is(SignInFactors.PasskeyAndOtp, OtpOnly, P | O);
        Is(SignInFactors.PasskeyAndOtp, KeyOnly, K);
        Is(SignInFactors.PasskeyAndOtp, Both, K | O);

        Is(SignInFactors.PasswordAndOtpOrPasskeyOnly, Neither, P);
        Is(SignInFactors.PasswordAndOtpOrPasskeyOnly, OtpOnly, P | O);
        Is(SignInFactors.PasswordAndOtpOrPasskeyOnly, KeyOnly, P, K);
        Is(SignInFactors.PasswordAndOtpOrPasskeyOnly, Both, P | O, K);
    }

    /// <summary>A security key without a PIN is a step after the password, never a first factor (§3.6).</summary>
    [TestMethod]
    public void AKeyThatDoesntVerifyTheUserIsASecondStepOnly()
    {
        var yubiKeyWithoutPin = new UserFactors(false, true, false);
        CollectionAssert.AreEquivalent(new[] { P | K }, SignInPolicy.For(SignInFactors.PasswordAndOtpOrPasskey, yubiKeyWithoutPin).ToList());
        CollectionAssert.AreEquivalent(new[] { P }, SignInPolicy.For(SignInFactors.PasswordAndOtpOrPasskeyOnly, yubiKeyWithoutPin).ToList());
        CollectionAssert.AreEquivalent(new[] { P }, SignInPolicy.For(SignInFactors.PasskeyAndOtp, yubiKeyWithoutPin).ToList(),
            "the password, and the gate asks for a key with a PIN");
    }

    [TestMethod]
    public void TheStepsSayWhatComesNext()
    {
        var step = SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, Both, P);
        Assert.AreEqual((false, O | K, true, "choose"), (step.Done, step.Next, step.Accepted, step.NextName));
        CollectionAssert.AreEqual(new[] { "totp", "passkey" }, step.Options.ToList());
        Assert.AreEqual("totp", SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, OtpOnly, P).NextName);
        Assert.AreEqual("passkey", SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, KeyOnly, P).NextName);
        Assert.IsTrue(SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, Both, P | K).Done);
        Assert.IsTrue(SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, Neither, P).Done);

        Assert.AreEqual("passkey", SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpAndPasskey, Both, P | O).NextName);
        Assert.AreEqual("totp", SignInPolicy.Evaluate(SignInFactors.PasskeyAndOtp, Both, K).NextName);
        Assert.IsTrue(SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskeyOnly, Both, K).Done);
        Assert.AreEqual("password", SignInPolicy.Evaluate(SignInFactors.PasswordAndOtpOrPasskey, KeyOnly, K).NextName);

        var refused = SignInPolicy.Evaluate(SignInFactors.PasskeyAndOtp, KeyOnly, P);
        Assert.IsFalse(refused.Accepted, "the password alone leads nowhere once there is a passkey");
    }

    [TestMethod]
    public void TheModeAndThePolicyComeFromTheConfigurationAndBadValuesStopTheStart()
    {
        PasskeySettings Of(params (string Key, string Value)[] values) =>
            new(new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build());

        var defaults = Of();
        Assert.AreEqual((SignInFactors.PasswordAndOtpOrPasskey, TotpPolicy.Optional, 5, null), (defaults.Mode, defaults.Policy, defaults.MaxPasskeys, defaults.RpId));
        Assert.IsNull(defaults.StartProblem());
        Assert.AreEqual(SignInFactors.PasskeyAndOtp, Of(("Auth:SignInFactors", "passkeyandotp")).Mode);
        Assert.ThrowsExactly<InvalidOperationException>(() => Of(("Auth:SignInFactors", "PasswordOrSomething")));
        Assert.ThrowsExactly<InvalidOperationException>(() => Of(("Auth:PasskeyPolicy", "Sometimes")));
        Assert.IsNotNull(Of(("Auth:SignInFactors", "PasskeyAndOtp")).StartProblem(), "passkeys needed, but no RP ID");
        Assert.IsNotNull(Of(("Auth:PasskeyPolicy", "Required")).StartProblem());

        var fromUrl = Of(("PublicBaseUrl", "https://PNMT.example.com:8443/"), ("Auth:SignInFactors", "PasskeyAndOtp"));
        Assert.AreEqual("pnmt.example.com", fromUrl.RpId);
        CollectionAssert.AreEqual(new[] { "https://pnmt.example.com:8443" }, fromUrl.Origins.ToList());
        Assert.IsNull(fromUrl.StartProblem());

        var own = Of(("Auth:Passkeys:RpId", "example.com"), ("Auth:Passkeys:Origins", "https://a.example.com, https://b.example.com/"), ("Auth:MaxPasskeys", "0"));
        CollectionAssert.AreEqual(new[] { "https://a.example.com", "https://b.example.com" }, own.Origins.ToList());
        Assert.AreEqual(1, own.MaxPasskeys, "at least one");
    }
}

/// <summary>The ceremonies (WebAuthn §7.1, §7.2) against a software authenticator, for each algorithm and each way to go wrong.</summary>
[TestClass]
public sealed class WebAuthnVerifierTests
{
    private static readonly string[] Origins = ["http://localhost"];

    private static (VerifiedRegistration Registration, byte[] Challenge) Register(SoftwareAuthenticator authenticator, bool requireUv = false)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var options = Options(challenge);
        var credential = authenticator.Create(options);
        return (WebAuthnVerifier.VerifyRegistration(new WebAuthnExpectation("localhost", Origins, challenge, requireUv),
            Base64Url.Decode(credential.Response!.ClientDataJson)!, Base64Url.Decode(credential.Response.AttestationObject)!, CoseAlgorithms.Supported), challenge);
    }

    private static PasskeyCreationOptions Options(byte[] challenge) => new(new PasskeyRp("localhost", "PNMT"),
        new PasskeyUser(Base64Url.Encode(Guid.NewGuid().ToByteArray()), "u", "U"), Base64Url.Encode(challenge), [], 1000, [],
        new PasskeySelection("preferred", false, "preferred"), "none", new PasskeyExtensions(true));

    private static VerifiedAssertion Assertion(SoftwareAuthenticator authenticator, byte[] publicKey, long stored, bool requireUv = false,
        bool tamper = false, string? rpId = null, byte[]? expectedChallenge = null)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var credential = authenticator.Get(new PasskeyRequestOptions(Base64Url.Encode(challenge), 1000, "localhost", [], "preferred"), tamper: tamper);
        return WebAuthnVerifier.VerifyAssertion(new WebAuthnExpectation(rpId ?? "localhost", Origins, expectedChallenge ?? challenge, requireUv),
            Base64Url.Decode(credential.Response!.ClientDataJson)!, Base64Url.Decode(credential.Response.AuthenticatorData)!,
            Base64Url.Decode(credential.Response.Signature)!, publicKey, stored);
    }

    [TestMethod]
    [DataRow(SoftwareAuthenticator.KeyType.Es256, CoseAlgorithms.Es256)]
    [DataRow(SoftwareAuthenticator.KeyType.EdDsa, CoseAlgorithms.EdDsa)]
    [DataRow(SoftwareAuthenticator.KeyType.Rs256, CoseAlgorithms.Rs256)]
    public void EachAlgorithmRegistersAndSigns(SoftwareAuthenticator.KeyType type, int algorithm)
    {
        var authenticator = new SoftwareAuthenticator(type);
        var (registration, _) = Register(authenticator);
        Assert.AreEqual(algorithm, registration.Algorithm);
        CollectionAssert.AreEqual(authenticator.CredentialId, registration.CredentialId);
        Assert.IsTrue(registration.UserVerified);

        var first = Assertion(authenticator, registration.PublicKey, registration.SignCount);
        Assert.AreEqual(1u, first.SignCount);
        Assert.AreEqual(2u, Assertion(authenticator, registration.PublicKey, first.SignCount).SignCount);
        Assert.ThrowsExactly<WebAuthnException>(() => Assertion(authenticator, registration.PublicKey, 2, tamper: true));
    }

    [TestMethod]
    public void WhatTheBrowserAndTheAuthenticatorSignedMustBeForThisRpAndChallenge()
    {
        var authenticator = new SoftwareAuthenticator();
        var (registration, _) = Register(authenticator);
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() => Assertion(authenticator, registration.PublicKey, 0, rpId: "evil.example")).Message,
            "RP ID");
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() =>
            Assertion(authenticator, registration.PublicKey, 0, expectedChallenge: RandomNumberGenerator.GetBytes(32))).Message, "challenge");

        authenticator.Origin = "https://phishing.example";
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() => Assertion(authenticator, registration.PublicKey, 0)).Message, "origin");
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() => Register(authenticator)).Message, "origin");
    }

    [TestMethod]
    public void AKeyWithoutAPinPassesUnlessUserVerificationIsRequired()
    {
        var yubiKey = new SoftwareAuthenticator(SoftwareAuthenticator.KeyType.EdDsa) { VerifiesUser = false };
        var (registration, _) = Register(yubiKey);
        Assert.IsFalse(registration.UserVerified);
        Assert.IsFalse(Assertion(yubiKey, registration.PublicKey, 0).UserVerified);
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() => Assertion(yubiKey, registration.PublicKey, 1, requireUv: true)).Message, "verify");
        Assert.ThrowsExactly<WebAuthnException>(() => Register(yubiKey, requireUv: true));
    }

    [TestMethod]
    public void ACounterThatDoesntGrowMeansAClone()
    {
        var authenticator = new SoftwareAuthenticator { Counter = 10 };
        var (registration, _) = Register(authenticator);
        Assert.AreEqual(11u, Assertion(authenticator, registration.PublicKey, 10).SignCount);
        authenticator.Counter = 5;
        StringAssert.Contains(Assert.ThrowsExactly<WebAuthnException>(() => Assertion(authenticator, registration.PublicKey, 11)).Message, "cloned");

        var synced = new SoftwareAuthenticator { CountsSignatures = false };
        var (passkey, _) = Register(synced);
        Assert.AreEqual(0u, Assertion(synced, passkey.PublicKey, 0).SignCount, "a passkey without a counter keeps 0");
        Assert.AreEqual(0u, Assertion(synced, passkey.PublicKey, 0).SignCount);
    }

    [TestMethod]
    public void BrokenInputIsRefusedNotThrown()
    {
        Assert.ThrowsExactly<WebAuthnException>(() => CoseKey.Read(new byte[] { 0xff, 0x00 }));
        Assert.ThrowsExactly<WebAuthnException>(() => AuthenticatorData.Parse(new byte[20]));
        var challenge = RandomNumberGenerator.GetBytes(32);
        var expectation = new WebAuthnExpectation("localhost", Origins, challenge, false);
        var clientData = Encoding.UTF8.GetBytes($"{{\"type\":\"webauthn.create\",\"challenge\":\"{Base64Url.Encode(challenge)}\",\"origin\":\"http://localhost\"}}");
        Assert.ThrowsExactly<WebAuthnException>(() => WebAuthnVerifier.VerifyRegistration(expectation, clientData, [0xa0], CoseAlgorithms.Supported));
        Assert.ThrowsExactly<WebAuthnException>(() => WebAuthnVerifier.VerifyRegistration(expectation, "not json"u8.ToArray(), [0xa0], CoseAlgorithms.Supported));
        Assert.IsNull(Base64Url.Decode("a"));
        CollectionAssert.AreEqual(new byte[] { 0xfb, 0xff }, Base64Url.Decode("-_8"));
    }
}

/// <summary>Adding, using and removing passkeys through the API, in the default mode (§3.3, §3.4).</summary>
[TestClass]
public sealed class PasskeyApiTests
{
    private static TestApp app = null!;
    private static FakeTimeProvider time = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => app = new TestApp(testSignIn: false, new Dictionary<string, string?> { ["Auth:MaxPasskeys"] = "2" });

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    [TestInitialize]
    public void Freeze()
    {
        var now = DateTimeOffset.UtcNow;
        time = new FakeTimeProvider(new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero));
        Clock.Provider = time;
    }

    [TestCleanup]
    public void Thaw() => Clock.Provider = TimeProvider.System;

    /// <summary>Adds a passkey on <paramref name="browser"/>'s fresh session.</summary>
    internal static async Task<PasskeyItem> AddAsync(Browser browser, SoftwareAuthenticator authenticator, string? name = null, object? stepUp = null)
    {
        var options = await (await browser.PostAsync("/api/v1/account/passkeys/options", stepUp ?? new { })).ReadAsync<PasskeyCreationOptions>();
        using var response = await browser.PostAsync("/api/v1/account/passkeys", new { name, credential = authenticator.Create(options) });
        return await response.ReadAsync<PasskeyItem>();
    }

    /// <summary>The passkey step of a sign-in under way (or a first one): its options, then the assertion.</summary>
    internal static async Task<HttpResponseMessage> PasskeyStepAsync(Browser browser, SoftwareAuthenticator authenticator, string? username = null,
        bool tamper = false)
    {
        var options = await (await browser.PostAsync("/api/v1/auth/login/passkey/options", new { username })).ReadAsync<PasskeyRequestOptions>();
        return await browser.PostAsync("/api/v1/auth/login/passkey", new { credential = authenticator.Get(options, tamper: tamper) });
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) => (await response.ProblemAsync()).GetProperty("code").GetString();

    private static async Task<List<string>> AuditAsync(Guid userId)
    {
        await using var db = app.NewDb();
        return await db.AuditLog.Where(l => l.UserId == userId || l.Subjects.Contains(userId)).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id)
            .Select(l => l.EventType + ":" + l.Detail).ToListAsync();
    }

    [TestMethod]
    public async Task APasskeyIsAddedOnAFreshSessionAndEndsTheOtherSessions()
    {
        var (id, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var browser = new Browser(app);
        var other = new Browser(app);
        await browser.LoginAsync(name, password);
        await other.LoginAsync(name, password);

        var list = await (await browser.GetAsync("/api/v1/account/passkeys")).ReadAsync<PasskeyList>();
        Assert.AreEqual((0, 2, true, "PasswordAndOtpOrPasskey", false), (list.Items.Count, list.Max, list.Available, list.Mode, list.Required));

        var key = new SoftwareAuthenticator(SoftwareAuthenticator.KeyType.EdDsa);
        var item = await AddAsync(browser, key, " YubiKey 5C ");
        Assert.AreEqual(("YubiKey 5C", true, true), (item.Name, item.IsUserVerifying, item.IsDiscoverable));
        CollectionAssert.AreEqual(new[] { "usb", "nfc" }, item.Transports.ToList());
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/hosts")).StatusCode, "this session continues");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/auth/me")).StatusCode, "the other one ends");
        var me = await (await browser.GetAsync("/api/v1/auth/me")).ReadAsync<MeResponse>();
        Assert.AreEqual(1, me.User.PasskeyCount);
        Assert.IsFalse(me.Flags.TotpSetupSuggested, "a passkey is a second step: no suggestion of the app");

        await using (var db = app.NewDb())
        {
            var stored = await db.UserPasskeys.SingleAsync(p => p.UserId == id);
            CollectionAssert.AreEqual(key.CredentialId, stored.CredentialId);
            Assert.AreEqual(CoseAlgorithms.EdDsa, stored.Algorithm);
        }
        CollectionAssert.Contains(await AuditAsync(id), "PasskeyAdded:\"YubiKey 5C\"");

        // The same key again is refused by the browser (excludeCredentials) and by PNMT.
        var options = await (await browser.PostAsync("/api/v1/account/passkeys/options", new { })).ReadAsync<PasskeyCreationOptions>();
        Assert.AreEqual(key.Id, options.ExcludeCredentials.Single().Id);
        Assert.AreEqual(("preferred", "preferred", "none"), (options.AuthenticatorSelection.ResidentKey, options.AuthenticatorSelection.UserVerification, options.Attestation));
        CollectionAssert.AreEqual(new[] { -7, -8, -257 }, options.PubKeyCredParams.Select(p => p.Alg).ToList());
        using var again = await browser.PostAsync("/api/v1/account/passkeys", new { credential = key.Create(options) });
        Assert.AreEqual("passkey_known", await CodeOf(again));
    }

    [TestMethod]
    public async Task AfterTenMinutesAddingOrRemovingAsksForThePassword()
    {
        var (id, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var browser = new Browser(app);
        await browser.LoginAsync(name, password);
        time.Advance(TimeSpan.FromMinutes(11));

        var list = await (await browser.GetAsync("/api/v1/account/passkeys")).ReadAsync<PasskeyList>();
        Assert.AreEqual("password", list.StepUpWith);
        Assert.IsTrue(list.FreshUntil < Clock.UtcNow);
        using var refused = await browser.PostAsync("/api/v1/account/passkeys/options", new { });
        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.IsTrue((await refused.ProblemAsync()).GetProperty("errors").TryGetProperty("password", out _));
        using var wrong = await browser.PostAsync("/api/v1/account/passkeys/options", new { password = "not-it" });
        Assert.AreEqual(HttpStatusCode.BadRequest, wrong.StatusCode);

        var key = new SoftwareAuthenticator();
        var item = await AddAsync(browser, key, stepUp: new { password });
        time.Advance(TimeSpan.FromMinutes(11));
        using var notYet = await browser.PostAsync($"/api/v1/account/passkeys/{item.Id}/remove", new { });
        Assert.AreEqual(HttpStatusCode.BadRequest, notYet.StatusCode);
        using var removed = await browser.PostAsync($"/api/v1/account/passkeys/{item.Id}/remove", new { password });
        Assert.AreEqual(HttpStatusCode.NoContent, removed.StatusCode);
        var audit = await AuditAsync(id);
        CollectionAssert.Contains(audit, "PasskeyFailed:confirming who it is before a passkey change: wrong password");
        CollectionAssert.Contains(audit, "PasskeyRemoved:\"Passkey 1\"");
    }

    [TestMethod]
    public async Task ThePasswordThenAPasskeySignsIn()
    {
        var (id, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var key = new SoftwareAuthenticator { VerifiesUser = false };
        Assert.IsFalse((await AddAsync(setup, key)).IsUserVerifying, "a YubiKey without a PIN");

        var browser = new Browser(app);
        Assert.AreEqual(new LoginResponse("passkey", null, null), await browser.LoginAsync(name, password));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/auth/me")).StatusCode, "not signed in yet");
        var options = await (await browser.PostAsync("/api/v1/auth/login/passkey/options", new { })).ReadAsync<PasskeyRequestOptions>();
        Assert.AreEqual(("localhost", "preferred", key.Id), (options.RpId, options.UserVerification, options.AllowCredentials.Single().Id));
        var challengeCookie = browser.Cookies[PasskeyChallenges.CookieName];

        using var done = await browser.PostAsync("/api/v1/auth/login/passkey", new { credential = key.Get(options) });
        var result = await done.ReadAsync<LoginResponse>();
        Assert.AreEqual("done", result.Next);
        Assert.AreEqual(name, result.User!.Username);
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/hosts")).StatusCode);
        CollectionAssert.Contains(await AuditAsync(id), "LoginSucceeded:with passkey");

        // The challenge is used up: the same challenge again is refused, even with a new password step.
        var replay = new Browser(app);
        await replay.LoginAsync(name, password);
        replay.Cookies[PasskeyChallenges.CookieName] = challengeCookie;
        using var used = await replay.PostAsync("/api/v1/auth/login/passkey", new { credential = key.Get(options) });
        Assert.AreEqual("login_expired", await CodeOf(used));
    }

    [TestMethod]
    public async Task WithTheAppAndAPasskeyTheUserChooses()
    {
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var secret = await TwoFactorLoginTests.EnrollAsync(setup);
        await AddAsync(setup, new SoftwareAuthenticator(), stepUp: new { password });

        var browser = new Browser(app);
        var step = await browser.LoginAsync(name, password);
        Assert.AreEqual("choose", step.Next);
        CollectionAssert.AreEqual(new[] { "totp", "passkey" }, step.Options!.ToList());
        using var code = await browser.PostAsync("/api/v1/auth/login/totp", new { code = TwoFactorLoginTests.Code(secret) });
        Assert.AreEqual("done", (await code.ReadAsync<LoginResponse>()).Next);
    }

    [TestMethod]
    public async Task AWrongSignatureCountsTowardsTheLockoutAndAnUnknownKeyForNobody()
    {
        var (id, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var key = new SoftwareAuthenticator();
        await AddAsync(setup, key);

        var browser = new Browser(app);
        await browser.LoginAsync(name, password);
        using var wrong = await PasskeyStepAsync(browser, key, tamper: true);
        Assert.AreEqual("invalid_passkey", await CodeOf(wrong));
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(1, (await db.Users.SingleAsync(u => u.Id == id)).FailedLoginCount);
        }
        CollectionAssert.Contains(await AuditAsync(id), "PasskeyFailed:\"Passkey 1\": the signature does not verify");

        using var stranger = await PasskeyStepAsync(browser, new SoftwareAuthenticator());
        Assert.AreEqual("invalid_passkey", await CodeOf(stranger));

        using var right = await PasskeyStepAsync(browser, key);
        Assert.AreEqual("done", (await right.ReadAsync<LoginResponse>()).Next, "the ticket survived the failures");
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(0, (await db.Users.SingleAsync(u => u.Id == id)).FailedLoginCount);
        }
    }

    [TestMethod]
    public async Task AClonedKeysCounterIsRefused()
    {
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var key = new SoftwareAuthenticator { Counter = 40 };
        await AddAsync(setup, key);
        var browser = new Browser(app);
        await browser.LoginAsync(name, password);
        Assert.AreEqual(HttpStatusCode.OK, (await PasskeyStepAsync(browser, key)).StatusCode);

        key.Counter = 3;
        var again = new Browser(app);
        await again.LoginAsync(name, password);
        Assert.AreEqual("invalid_passkey", await CodeOf(await PasskeyStepAsync(again, key)));
    }

    [TestMethod]
    public async Task TheLimitTheLastOneAndTheAdminsReset()
    {
        var (id, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var browser = new Browser(app);
        await browser.LoginAsync(name, password);
        var first = await AddAsync(browser, new SoftwareAuthenticator());
        await AddAsync(browser, new SoftwareAuthenticator(SoftwareAuthenticator.KeyType.Rs256));
        using var third = await browser.PostAsync("/api/v1/account/passkeys/options", new { });
        Assert.AreEqual("passkey_limit", await CodeOf(third));

        var renamed = await (await browser.SendAsync(HttpMethod.Put, $"/api/v1/account/passkeys/{first.Id}", new { name = "Phone" })).ReadAsync<PasskeyItem>();
        Assert.AreEqual("Phone", renamed.Name);
        using var blank = await browser.SendAsync(HttpMethod.Put, $"/api/v1/account/passkeys/{first.Id}", new { name = " " });
        Assert.AreEqual(HttpStatusCode.BadRequest, blank.StatusCode);

        // Optional: the last one may go too.
        Assert.AreEqual(HttpStatusCode.NoContent, (await browser.PostAsync($"/api/v1/account/passkeys/{first.Id}/remove", new { })).StatusCode);

        var admin = new Browser(app);
        await admin.LoginAsync(TestUsers.NameOf(Roles.Admin), TestUsers.Password);
        var user = await (await admin.GetAsync($"/api/v1/users/{id}")).ReadAsync<UserItem>();
        Assert.AreEqual(1, user.PasskeyCount);
        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{id}/reset-passkeys")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/auth/me")).StatusCode, "their sessions end");
        Assert.AreEqual("done", (await new Browser(app).LoginAsync(name, password)).Next, "the password alone again");
        CollectionAssert.Contains(await AuditAsync(id), "PasskeysReset:1 passkey");
    }

    [TestMethod]
    public async Task TheDaysConfirmationTakesAPasskey()
    {
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var key = new SoftwareAuthenticator { VerifiesUser = false };
        await AddAsync(setup, key);
        var browser = new Browser(app);
        await browser.LoginAsync(name, password);
        Assert.AreEqual(HttpStatusCode.OK, (await PasskeyStepAsync(browser, key)).StatusCode);

        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(1));
        var me = await (await browser.GetAsync("/api/v1/auth/me")).ReadAsync<MeResponse>();
        Assert.IsTrue(me.Session.TotpDue);
        using var held = await browser.GetAsync("/api/v1/hosts");
        Assert.AreEqual("totp_due", await CodeOf(held));

        var options = await (await browser.PostAsync("/api/v1/auth/passkey/daily/options")).ReadAsync<PasskeyRequestOptions>();
        Assert.AreEqual(key.Id, options.AllowCredentials.Single().Id);
        using var confirmed = await browser.PostAsync("/api/v1/auth/passkey/daily", new { credential = key.Get(options) });
        Assert.AreEqual(HttpStatusCode.NoContent, confirmed.StatusCode, await confirmed.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/hosts")).StatusCode);
    }

    [TestMethod]
    public async Task TheMethodsAndAPasswordOnlyUserAreAsBefore()
    {
        var methods = await (await new Browser(app).GetAsync("/api/v1/auth/methods")).ReadAsync<AuthMethods>();
        Assert.AreEqual(new AuthMethods(true, false), methods);
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var login = await new Browser(app).LoginAsync(name, password);
        Assert.AreEqual("done", login.Next);
        Assert.AreEqual(new SessionFlags(false, false, true), login.Flags);
    }
}

/// <summary>The other modes (§3.2): a passkey first, the password refused once there is one, the gates.</summary>
[TestClass]
public sealed class PasskeyModeTests
{
    private static readonly Dictionary<string, string?> Localhost = new()
    {
        ["Auth:Passkeys:RpId"] = "localhost",
        ["Auth:Passkeys:Origins"] = "http://localhost",
    };

    private static TestApp Mode(string mode, string? policy = null) => new(testSignIn: false, new Dictionary<string, string?>(Localhost)
    {
        ["Auth:SignInFactors"] = mode,
        ["Auth:PasskeyPolicy"] = policy,
    });

    private static async Task<string?> CodeOf(HttpResponseMessage response) => (await response.ProblemAsync()).GetProperty("code").GetString();

    [TestMethod]
    public async Task OrPasskeyOnlyLetsAVerifyingPasskeySignInAlone()
    {
        using var app = Mode("PasswordAndOtpOrPasskeyOnly");
        Assert.AreEqual(new AuthMethods(true, true), await (await new Browser(app).GetAsync("/api/v1/auth/methods")).ReadAsync<AuthMethods>());
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var phone = new SoftwareAuthenticator();
        await PasskeyApiTests.AddAsync(setup, phone);

        // Discoverable: no name, no list; the browser offers the passkey.
        var browser = new Browser(app);
        var options = await (await browser.PostAsync("/api/v1/auth/login/passkey/options", new { })).ReadAsync<PasskeyRequestOptions>();
        Assert.AreEqual((0, "required"), (options.AllowCredentials.Count, options.UserVerification));
        using var done = await browser.PostAsync("/api/v1/auth/login/passkey", new { credential = phone.Get(options) });
        Assert.AreEqual("done", (await done.ReadAsync<LoginResponse>()).Next);

        // The password alone still signs in (no 2FA: "not configured, not required").
        Assert.AreEqual("done", (await new Browser(app).LoginAsync(name, password)).Next);

        // A YubiKey without a PIN: by name, only the keys that may sign in alone are offered; it is refused alone.
        var yubiKey = new SoftwareAuthenticator { VerifiesUser = false };
        await PasskeyApiTests.AddAsync(setup, yubiKey, stepUp: new { password });
        var byName = await (await new Browser(app).PostAsync("/api/v1/auth/login/passkey/options", new { username = name.ToUpperInvariant() }))
            .ReadAsync<PasskeyRequestOptions>();
        Assert.AreEqual(phone.Id, byName.AllowCredentials.Single().Id);
        Assert.AreEqual("invalid_passkey", await CodeOf(await PasskeyApiTests.PasskeyStepAsync(new Browser(app), yubiKey)));
    }

    [TestMethod]
    public async Task AnUnknownNameGetsTheSameStandInEveryTime()
    {
        using var app = Mode("PasswordAndOtpOrPasskeyOnly");
        async Task<string> StandIn(string username) =>
            (await (await new Browser(app).PostAsync("/api/v1/auth/login/passkey/options", new { username })).ReadAsync<PasskeyRequestOptions>())
            .AllowCredentials.Single().Id;
        var nobody = $"nobody-{Guid.NewGuid():N}";
        Assert.AreEqual(await StandIn(nobody), await StandIn(nobody));
        Assert.AreNotEqual(await StandIn(nobody), await StandIn(nobody + "x"));
        var (_, name, _) = await TwoFactorLoginTests.NewUserAsync(app);
        Assert.AreEqual(43, (await StandIn(name)).Length, "a user without passkeys looks the same: 32 bytes");
    }

    [TestMethod]
    public async Task PasskeyAndOtpAsksForAPasskeyThenRefusesThePasswordAlone()
    {
        using var app = Mode("PasskeyAndOtp");
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var browser = new Browser(app);
        var login = await browser.LoginAsync(name, password);
        Assert.AreEqual("done", login.Next, "the password starts a new user");
        Assert.IsTrue(login.Flags!.PasskeySetupRequired);
        using var held = await browser.GetAsync("/api/v1/hosts");
        Assert.AreEqual("passkey_setup_required", await CodeOf(held));

        var key = new SoftwareAuthenticator(SoftwareAuthenticator.KeyType.EdDsa);
        var item = await PasskeyApiTests.AddAsync(browser, key);
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/hosts")).StatusCode, "the gate is open");
        var list = await (await browser.GetAsync("/api/v1/account/passkeys")).ReadAsync<PasskeyList>();
        Assert.IsTrue(list.Required);
        using var last = await browser.PostAsync($"/api/v1/account/passkeys/{item.Id}/remove", new { });
        Assert.AreEqual("passkey_required", await CodeOf(last));

        using var passwordAlone = await new Browser(app).PostAsync("/api/v1/auth/login", new { username = name, password });
        Assert.AreEqual(HttpStatusCode.Unauthorized, passwordAlone.StatusCode);
        Assert.AreEqual("passkey_required", await CodeOf(passwordAlone));

        using var first = await PasskeyApiTests.PasskeyStepAsync(new Browser(app), key);
        Assert.AreEqual("done", (await first.ReadAsync<LoginResponse>()).Next);
    }

    [TestMethod]
    public async Task AllThreeAskForTheCodeAndThePasskey()
    {
        using var app = Mode("PasswordAndOtpAndPasskey");
        var (_, name, password) = await TwoFactorLoginTests.NewUserAsync(app);
        var setup = new Browser(app);
        await setup.LoginAsync(name, password);
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        Clock.Provider = time;
        try
        {
            var secret = await TwoFactorLoginTests.EnrollAsync(setup);
            var key = new SoftwareAuthenticator();
            await PasskeyApiTests.AddAsync(setup, key, stepUp: new { password });

            var browser = new Browser(app);
            Assert.AreEqual("choose", (await browser.LoginAsync(name, password)).Next);
            using var code = await browser.PostAsync("/api/v1/auth/login/totp", new { code = TwoFactorLoginTests.Code(secret) });
            Assert.AreEqual(new LoginResponse("passkey", null, null), await code.ReadAsync<LoginResponse>());
            using var done = await PasskeyApiTests.PasskeyStepAsync(browser, key);
            Assert.AreEqual("done", (await done.ReadAsync<LoginResponse>()).Next);
        }
        finally
        {
            Clock.Provider = TimeProvider.System;
        }
    }

    [TestMethod]
    public async Task APolicyForAdminsGatesAdminsOnly()
    {
        using var app = Mode("PasswordAndOtpOrPasskey", "RequiredForAdmins");
        var (_, adminName, adminPassword) = await TwoFactorLoginTests.NewUserAsync(app, Roles.Admin);
        var (_, userName, userPassword) = await TwoFactorLoginTests.NewUserAsync(app);
        Assert.IsTrue((await new Browser(app).LoginAsync(adminName, adminPassword)).Flags!.PasskeySetupRequired);
        Assert.IsFalse((await new Browser(app).LoginAsync(userName, userPassword)).Flags!.PasskeySetupRequired);
    }

    [TestMethod]
    public void WithoutAnAddressAModeThatNeedsPasskeysDoesntStart()
    {
        using var app = new TestApp(testSignIn: false, new Dictionary<string, string?> { ["Auth:SignInFactors"] = "PasskeyAndOtp" });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => app.CreateClient());
        StringAssert.Contains(error.Message, "PublicBaseUrl");
    }
}

/// <summary>The CLI's reset (`pnmtd users reset-passkeys`) through the shared service.</summary>
[TestClass]
public sealed class PasskeyResetTests
{
    [TestMethod]
    public async Task TheResetRemovesThemAndLiftsTheLockout()
    {
        using var app = new TestApp();
        await using var db = app.NewDb();
        var accounts = new UserAccounts(db);
        var (user, _) = await accounts.CreateAsync($"r{Guid.NewGuid():N}"[..20], null, false, null, $"pw-{Guid.NewGuid():N}", AuditContext.Cli);
        db.UserPasskeys.Add(new Models.Db.UserPasskeyEntity
        {
            Id = Guid.NewGuid(), UserId = user.Id, CredentialId = RandomNumberGenerator.GetBytes(16), PublicKey = [1], Algorithm = -7, Name = "Key",
            CreatedAt = Clock.UtcNow,
        });
        user.LockoutEnd = Clock.UtcNow.AddMinutes(5);
        await db.SaveChangesAsync();
        var stamp = user.SecurityStamp;

        Assert.AreEqual(1, await PasskeyService.ResetAsync(db, accounts, null, user.Id, AuditContext.Cli));
        Assert.AreEqual(0, await db.UserPasskeys.CountAsync(p => p.UserId == user.Id));
        Assert.IsNull(user.LockoutEnd);
        Assert.AreNotEqual(stamp, user.SecurityStamp);
        Assert.AreEqual(0, await PasskeyService.ResetAsync(db, accounts, null, user.Id, AuditContext.Cli));
    }
}
