namespace PNMTD.Auth.Passkeys;

/// <summary>The factors of a sign-in (docs/more-features-2-plan.md §3.2): the password, the authenticator app's code, a passkey.</summary>
[Flags]
public enum SignInFactor
{
    None = 0,
    Password = 1,
    Otp = 2,
    Passkey = 4,
}

/// <summary><c>Auth__SignInFactors</c>: how the factors combine (§3.2).</summary>
public enum SignInFactors
{
    /// <summary>P ∧ O ∧ K.</summary>
    PasswordAndOtpAndPasskey,

    /// <summary>P ∧ (O ∨ K): the default, today's sign-in for everyone without passkeys.</summary>
    PasswordAndOtpOrPasskey,

    /// <summary>K ∧ O: the password only until the first passkey (it implies <c>PasskeyPolicy=Required</c>).</summary>
    PasskeyAndOtp,

    /// <summary>(P ∧ O) ∨ K.</summary>
    PasswordAndOtpOrPasskeyOnly,
}

/// <summary>What a user has set up: the factors that count for them (§3.2: a factor not configured is not required).</summary>
/// <param name="HasOtp">2FA with the authenticator app is on.</param>
/// <param name="HasPasskey">At least one passkey or security key: enough as a step after the password.</param>
/// <param name="HasVerifyingPasskey">At least one that verified the user (PIN, biometrics): enough on its own, as a first factor.</param>
public sealed record UserFactors(bool HasOtp, bool HasPasskey, bool HasVerifyingPasskey);

/// <summary>Where a sign-in stands: done, or the factors that may come next (any one of them).</summary>
public sealed record SignInStep(bool Done, SignInFactor Next, bool Accepted)
{
    /// <summary>The API's <c>next</c>: done, totp, passkey, password or choose.</summary>
    public string NextName => Done ? "done" : Next switch
    {
        SignInFactor.Otp => "totp",
        SignInFactor.Passkey => "passkey",
        SignInFactor.Password => "password",
        _ => "choose",
    };

    /// <summary>The API's <c>options</c>: totp, passkey, password.</summary>
    public IReadOnlyList<string> Options =>
    [
        .. Next.HasFlag(SignInFactor.Otp) ? ["totp"] : Array.Empty<string>(),
        .. Next.HasFlag(SignInFactor.Passkey) ? ["passkey"] : Array.Empty<string>(),
        .. Next.HasFlag(SignInFactor.Password) ? ["password"] : Array.Empty<string>(),
    ];
}

/// <summary>
/// The rule of §3.2 on each mode's formula. A factor the user hasn't set up isn't required: in an AND it is left out, in an OR it is an
/// alternative that isn't there (when none of an OR's alternatives is, the OR is left out). The formula then becomes its alternatives
/// (sets of factors); one complete alternative signs in. A passkey without the password in its alternative counts only when it verifies
/// the user, and an alternative without the password or a passkey is dropped (a code is never enough alone). When none is left, the
/// password (with the code, if the user has 2FA) signs in: that is how new users and admin resets start in every mode.
/// </summary>
public static class SignInPolicy
{
    private const SignInFactor P = SignInFactor.Password;
    private const SignInFactor O = SignInFactor.Otp;
    private const SignInFactor K = SignInFactor.Passkey;

    /// <summary>A formula: a factor, or all of (AND) or one of (OR) its parts.</summary>
    private sealed record Formula(SignInFactor Factor, bool All, Formula[] Parts)
    {
        public static Formula Of(SignInFactor factor) => new(factor, false, []);

        public static Formula And(params Formula[] parts) => new(SignInFactor.None, true, parts);

        public static Formula Or(params Formula[] parts) => new(SignInFactor.None, false, parts);
    }

    private static Formula FormulaOf(SignInFactors mode) => mode switch
    {
        SignInFactors.PasswordAndOtpAndPasskey => Formula.And(Formula.Of(P), Formula.Of(O), Formula.Of(K)),
        SignInFactors.PasswordAndOtpOrPasskey => Formula.And(Formula.Of(P), Formula.Or(Formula.Of(O), Formula.Of(K))),
        SignInFactors.PasskeyAndOtp => Formula.And(Formula.Of(K), Formula.Of(O)),
        SignInFactors.PasswordAndOtpOrPasskeyOnly => Formula.Or(Formula.And(Formula.Of(P), Formula.Of(O)), Formula.Of(K)),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>The formula's alternatives with the factors <paramref name="has"/> says are set up; null when nothing of it is left.</summary>
    private static List<SignInFactor>? Reduce(Formula formula, Func<SignInFactor, bool> has)
    {
        if (formula.Parts.Length == 0)
        {
            return has(formula.Factor) ? [formula.Factor] : null;
        }
        var parts = formula.Parts.Select(p => Reduce(p, has)).Where(p => p is not null).Select(p => p!).ToList();
        if (parts.Count == 0)
        {
            return null;
        }
        if (!formula.All)
        {
            return parts.SelectMany(p => p).Distinct().ToList();
        }
        IEnumerable<SignInFactor> product = [SignInFactor.None];
        foreach (var part in parts)
        {
            product = product.SelectMany(a => part.Select(b => a | b)).ToList();
        }
        return product.Distinct().ToList();
    }

    /// <summary>The alternatives that apply to <paramref name="user"/>, reduced to what they have set up.</summary>
    public static IReadOnlyList<SignInFactor> For(SignInFactors mode, UserFactors user)
    {
        var reduced = Reduce(FormulaOf(mode), f => f switch
        {
            P => true,
            O => user.HasOtp,
            K => user.HasPasskey,
            _ => false,
        }) ?? [];
        var result = reduced
            .Where(a => !a.HasFlag(K) || a.HasFlag(P) || user.HasVerifyingPasskey)
            .Where(a => (a & (P | K)) != 0)
            .ToList();
        if (result.Count == 0)
        {
            result.Add(user.HasOtp ? P | O : P);
        }
        return result;
    }

    /// <summary>
    /// After the factors in <paramref name="satisfied"/>: done when one alternative is complete; otherwise the factors that lead on.
    /// <see cref="SignInStep.Accepted"/> is false when no alternative contains them all (a password where only a passkey signs in).
    /// </summary>
    public static SignInStep Evaluate(SignInFactors mode, UserFactors user, SignInFactor satisfied)
    {
        var alternatives = For(mode, user);
        if (alternatives.Any(a => (a & ~satisfied) == 0))
        {
            return new SignInStep(true, SignInFactor.None, true);
        }
        var open = alternatives.Where(a => (a & satisfied) == satisfied).ToList();
        var next = open.Aggregate(SignInFactor.None, (all, a) => all | (a & ~satisfied));
        return new SignInStep(false, next, open.Count > 0);
    }

    /// <summary>
    /// Whether a passkey must be added before anything else (the gate passkey_setup_required): <c>PasskeyPolicy</c> requires one, or the
    /// mode is <see cref="SignInFactors.PasskeyAndOtp"/>, which needs one that verifies the user.
    /// </summary>
    public static bool PasskeySetupRequired(PasskeySettings settings, bool isAdmin, UserFactors user) =>
        settings.Available && (settings.Mode == SignInFactors.PasskeyAndOtp
            ? !user.HasVerifyingPasskey
            : !user.HasPasskey && AuthService.TotpRequired(settings.Policy, isAdmin));

    /// <summary>Whether the user may remove a passkey and keep <paramref name="remaining"/> others: not the last one a rule requires.</summary>
    public static bool MayRemove(PasskeySettings settings, bool isAdmin, UserFactors remaining) =>
        !PasskeySetupRequired(settings, isAdmin, remaining);

    /// <summary>"with 2FA", "with passkey", "with passkey and 2FA": the audit's detail of a sign-in.</summary>
    public static string? Describe(SignInFactor factors) => (factors.HasFlag(K), factors.HasFlag(O)) switch
    {
        (true, true) => "with passkey and 2FA",
        (true, false) => "with passkey",
        (false, true) => "with 2FA",
        _ => null,
    };
}

/// <summary>
/// The passkey settings (§3.1), read once: the mode, the policy, the limit, and the relying party (RP ID, origins, name), which come
/// from <c>Auth__Passkeys__*</c> or else from <c>PublicBaseUrl</c>. Without either, passkeys work only on localhost (dev, e2e).
/// </summary>
public sealed class PasskeySettings
{
    public SignInFactors Mode { get; }

    public TotpPolicy Policy { get; }

    public int MaxPasskeys { get; }

    /// <summary>Null: from the request, on localhost only.</summary>
    public string? RpId { get; }

    public IReadOnlyList<string> Origins { get; }

    public string RpName { get; }

    /// <summary>Whether passkeys work at all: an RP ID configured (or localhost's, decided per request).</summary>
    public bool Available => RpId is not null || localhostOnly;

    private readonly bool localhostOnly;

    public PasskeySettings(IConfiguration configuration)
    {
        Mode = ParseMode(configuration["Auth:SignInFactors"]);
        var policy = configuration["Auth:PasskeyPolicy"];
        Policy = string.IsNullOrWhiteSpace(policy) ? TotpPolicy.Optional
            : Enum.TryParse<TotpPolicy>(policy.Trim(), ignoreCase: true, out var p) && Enum.IsDefined(p) ? p
            : throw new InvalidOperationException($"Auth__PasskeyPolicy is \"{policy}\": Optional, RequiredForAdmins or Required.");
        MaxPasskeys = Math.Max(1, configuration.GetValue("Auth:MaxPasskeys", 5));
        RpName = string.IsNullOrWhiteSpace(configuration["Auth:Passkeys:RpName"])
            ? TwoFactorService.Issuer(configuration)
            : configuration["Auth:Passkeys:RpName"]!.Trim();

        var publicBase = Uri.TryCreate(configuration["PublicBaseUrl"], UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : null;
        var rpId = configuration["Auth:Passkeys:RpId"]?.Trim();
        RpId = string.IsNullOrEmpty(rpId) ? publicBase?.IdnHost.ToLowerInvariant() : rpId.ToLowerInvariant();
        var origins = (configuration["Auth:Passkeys:Origins"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(o => o.TrimEnd('/')).ToList();
        if (origins.Count == 0 && publicBase is not null)
        {
            origins.Add(publicBase.GetLeftPart(UriPartial.Authority));
        }
        Origins = origins;
        localhostOnly = RpId is null;
        if (RpId is not null && Origins.Count == 0)
        {
            throw new InvalidOperationException("Auth__Passkeys__RpId is set without PublicBaseUrl: set Auth__Passkeys__Origins too (https://pnmt.example.com).");
        }
    }

    public static SignInFactors ParseMode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? SignInFactors.PasswordAndOtpOrPasskey
        : Enum.TryParse<SignInFactors>(value.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode) ? mode
        : throw new InvalidOperationException(
            $"Auth__SignInFactors is \"{value}\": PasswordAndOtpAndPasskey, PasswordAndOtpOrPasskey, PasskeyAndOtp or PasswordAndOtpOrPasskeyOnly.");

    /// <summary>Whether the login page offers a passkey first, before the password (§3.3).</summary>
    public bool PasskeyFirst => Mode is SignInFactors.PasskeyAndOtp or SignInFactors.PasswordAndOtpOrPasskeyOnly;

    /// <summary>
    /// The relying party for a request: the configured one, or on localhost the request's own (http://localhost:8080 in e2e). Null
    /// when passkeys aren't available here.
    /// </summary>
    public (string RpId, IReadOnlyList<string> Origins)? For(HttpRequest request)
    {
        if (RpId is not null)
        {
            return (RpId, Origins);
        }
        var host = request.Host.Host;
        if (!string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return ("localhost", [$"{request.Scheme}://{request.Host.Value}"]);
    }

    /// <summary>Whether this request can use passkeys (the localhost rule).</summary>
    public bool AvailableFor(HttpRequest request) => For(request) is not null;

    /// <summary>When the configuration needs passkeys but nothing says where PNMT lives, the start fails with this.</summary>
    public string? StartProblem() =>
        RpId is null && (Mode == SignInFactors.PasskeyAndOtp || Policy != TotpPolicy.Optional)
            ? $"Auth__SignInFactors={Mode} or Auth__PasskeyPolicy={Policy} needs passkeys, which need PublicBaseUrl (https://pnmt.example.com) or Auth__Passkeys__RpId."
            : null;
}
