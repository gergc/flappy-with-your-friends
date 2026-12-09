namespace FlappyCore;

/// <summary>
/// One player's Glicko-2 state on the published (Elo-style) rating scale:
/// a rating, a rating deviation (uncertainty), and a volatility (expected
/// fluctuation). Follows Glickman's "Example of the Glicko-2 system" paper,
/// including the March 2022 revision of the volatility iteration, and works
/// on the Glicko-2 internal scale (ratings divided by <see cref="Scale"/>).
/// </summary>
public readonly record struct Glicko2State(double Rating, double Rd, double Vol)
{
    /// <summary>Published-scale <-> Glicko-2-scale conversion factor.</summary>
    public const double Scale = 173.7178;
    public const double DefaultRating = 1500;
    public const double DefaultRd = 350;
    public const double DefaultVol = 0.06;

    /// <summary>
    /// System constant constraining the volatility iteration. Reasonable
    /// choices are between 0.3 and 1.2; 0.5 is the reference default.
    /// </summary>
    public const double DefaultTau = 0.5;

    /// <summary>The state a brand-new player starts with.</summary>
    public static Glicko2State Fresh => new(DefaultRating, DefaultRd, DefaultVol);

    /// <summary>
    /// Update this player's state for one rating period against every other
    /// participant (outcome 1 = win, 0.5 = draw, 0 = loss). With no matches
    /// the state is returned unchanged — the caller decides what a player
    /// who did not play means for the ladder.
    /// </summary>
    public Glicko2State Update(IReadOnlyList<(Glicko2State Opponent, double Outcome)> matches, double tau = DefaultTau)
    {
        if (matches.Count == 0) return this;

        double mu = (Rating - DefaultRating) / Scale;
        double phi = Rd / Scale;

        // Steps 3 + 4: the estimated variance of the period's outcome and the
        // raw improvement signal. Only the OPPONENTS' ratings/RDs enter here.
        double sumVar = 0, sumDelta = 0;
        foreach (var (opponent, outcome) in matches)
        {
            double oppMu = (opponent.Rating - DefaultRating) / Scale;
            double oppPhi = opponent.Rd / Scale;
            double g = 1 / Math.Sqrt(1 + 3 * oppPhi * oppPhi / (Math.PI * Math.PI));
            double e = 1 / (1 + Math.Exp(-g * (mu - oppMu)));
            sumVar += g * g * e * (1 - e);
            sumDelta += g * (outcome - e);
        }
        if (sumVar <= 0) return this;   // degenerate period: no information to update with
        double v = 1 / sumVar;
        double delta = v * sumDelta;

        // Step 5: the new volatility.
        double newVol = UpdateVolatility(phi, v, delta, Vol, tau);

        // Steps 6 + 7: pre-period RD (volatility added back in), then the
        // post-period RD and the new rating.
        phi = Math.Sqrt(phi * phi + newVol * newVol);
        phi = 1 / Math.Sqrt(1 / (phi * phi) + 1 / v);
        mu += phi * phi * sumDelta;

        return new Glicko2State(mu * Scale + DefaultRating, phi * Scale, newVol);
    }

    /// <summary>
    /// Step 5 of the paper: solve for the new volatility with the regula
    /// falsi iteration ("new procedure"), March 2022 revision (the sign test
    /// is &lt;= so a zero crossing on the boundary still swaps the bracket).
    /// </summary>
    private static double UpdateVolatility(double phi, double v, double delta, double vol, double tau)
    {
        double initialLogVariance = Math.Log(vol * vol);
        double A = initialLogVariance;
        double F(double x)
        {
            double ex = Math.Exp(x);
            double d = phi * phi + v + ex;
            return ex * (delta * delta - phi * phi - v - ex) / (2 * d * d) - (x - initialLogVariance) / (tau * tau);
        }

        double B;
        if (delta * delta > phi * phi + v) B = Math.Log(delta * delta - phi * phi - v);
        else
        {
            // Walk left from A until the iteration function turns positive.
            int k = 1;
            while (k < 1000 && F(A - k * tau) < 0) k++;
            B = A - k * tau;
        }

        double fA = F(A), fB = F(B);
        const double epsilon = 1e-7;
        while (Math.Abs(B - A) > epsilon)
        {
            double C = A + (A - B) * fA / (fB - fA);
            double fC = F(C);
            if (fC * fB <= 0) { A = B; fA = fB; }
            else fA /= 2;
            B = C; fB = fC;
        }
        return Math.Exp(A / 2);
    }
}