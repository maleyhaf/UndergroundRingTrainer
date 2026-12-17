using System;
using FightTrainer.Core;
using FightTrainer.Rounds;
using FightTrainer.Training;

namespace FightTrainer.InputSources
{
    /// <summary>
    /// All the knobs that set the Rookie's pace. Serializable so they show up (and can be tuned live)
    /// in the Inspector on the GreyboxGame object. Defaults are tuned for a first-time player.
    /// </summary>
    [Serializable]
    public class RookieProfile
    {
        /// <summary>Ticks between decisions. 12 = 0.2s, roughly a beginner's reaction time.</summary>
        public int decisionInterval = 12;

        // Stalk (out of range): approach in bursts, pausing to size the opponent up.
        public float stalkForward = 0.45f;
        public float stalkPause = 0.30f;
        public float stalkCircle = 0.22f;
        public float stalkDash = 0.03f;           // only when far away

        // Engage (in range): a short burst of punches, then reset.
        public int burstMinPunches = 1;
        public int burstMaxPunches = 3;
        public float engageHeavyShare = 0.18f;    // share of punches that are Heavies
        public float engageHesitate = 0.25f;      // chance to just stand there instead of punching
        public float engageGuardUp = 0.15f;       // chance to raise the guard instead of punching

        // Reset (after a burst, or after getting hit): back off and breathe.
        public int resetMinTicks = 45;            // 0.75s
        public int resetMaxTicks = 100;           // ~1.7s
        public float resetOnHitChance = 0.6f;     // chance getting hit sends it into a reset

        // Defense (any phase).
        public float dodgeChance = 0.12f;
        public float blockWhenThreatened = 0.30f;
        public float blockWhenThreatenedLowHp = 0.65f;

        /// <summary>Before a Heavy, the Rookie pauses for one decision: a readable tell.</summary>
        public bool heavyTell = true;

        /// <summary>
        /// Off: the Rookie throws single punches (it lets go of the button once the punch starts).
        /// On: it keeps holding the button, so a landed punch chains into a combo automatically.
        /// </summary>
        public bool chainCombos = false;
    }

    /// <summary>
    /// The "Rookie AI" fallback brain from PDD §3, used before any training data exists:
    ///   - if close -> jab (sometimes heavy)
    ///   - if low HP -> block more
    ///   - random dodge chance
    /// plus basic ring sense (circling, escaping the ropes, cutting off a trapped opponent).
    ///
    /// It fights with a beginner's RHYTHM so a first-time player can keep up and spot openings:
    ///   STALK  -> walks in, pausing to size you up
    ///   ENGAGE -> throws a short burst (1-3 punches); pauses before a Heavy (the "tell")
    ///   RESET  -> backs off / circles for ~1s with its guard mostly down, then stalks again
    /// It also reacts slower than the player (decides every 0.2s by default).
    /// Full reference: Docs/rookie_ai.md
    /// </summary>
    public class RookieAI : IInputSource
    {
        public enum Phase { Stalk, Engage, Reset }

        public string SourceTag { get { return "rookie"; } }
        public bool IsHuman { get { return false; } }

        public RookieProfile profile;

        /// <summary>Last decision and current phase, for the debug overlay.</summary>
        public FighterAction LastDecision { get; private set; }
        public string LastReason { get; private set; }
        public Phase CurrentPhase { get; private set; }

        /// <summary>Room behind (world units) below which the Rookie feels trapped against the ropes.</summary>
        public float trappedSpace = 1.0f;

        private readonly Random rng;
        private int ticksUntilDecision;
        private bool circleLeft;
        private int resetTicksLeft;
        private int punchesThisBurst;
        private int burstTarget;
        private bool heavyLoaded;
        private float lastHp = -1f;

        public RookieAI(int seed) : this(seed, new RookieProfile()) { }

        public RookieAI(int seed, RookieProfile profile)
        {
            this.profile = profile;
            rng = new Random(seed);
            LastReason = "";
            circleLeft = rng.NextDouble() < 0.5;
            CurrentPhase = Phase.Stalk;
            NewBurst();
        }

        public FighterAction GetAction(FightMatch match, int fighterIndex)
        {
            Fighter me = match.sim.fighters[fighterIndex];

            // Phase timers run every tick, not just on decisions.
            if (resetTicksLeft > 0) resetTicksLeft--;
            if (lastHp < 0f || me.hp > lastHp) lastHp = me.hp; // new fight / patched up
            bool gotHit = me.hp < lastHp - 0.01f;
            lastHp = me.hp;
            if (gotHit && CurrentPhase != Phase.Reset && rng.NextDouble() < profile.resetOnHitChance)
                StartReset();

            if (ticksUntilDecision > 0)
            {
                ticksUntilDecision--;
                // Single punches: once the punch has started, let go so it doesn't chain.
                if (!profile.chainCombos && FighterActions.IsAttack(LastDecision) && me.mode == FighterMode.Attack)
                    return FighterAction.Idle;
                return LastDecision;
            }
            ticksUntilDecision = Math.Max(1, profile.decisionInterval) - 1;
            LastDecision = Decide(match, fighterIndex);
            return LastDecision;
        }

        private FighterAction Decide(FightMatch match, int i)
        {
            FightConfig c = match.config;
            FightSim sim = match.sim;
            RookieProfile p = profile;
            Fighter me = sim.fighters[i];
            Fighter opp = sim.Opponent(me);
            Vec2 u = sim.ToOpponent(me);

            float gap = sim.Distance - c.fighterWidth;          // space between the two bodies
            bool inJabRange = gap <= c.jab.reach;
            bool lowHp = me.hp < c.maxHp * 0.35f;
            bool lowStamina = me.stamina < 15f;
            bool oppWindingUp = opp.Phase(c) == AttackPhase.Startup;
            bool trapped = me.inCorner || StateEncoder.SpaceAlong(me.pos, -u, c.ringHalfSize) < trappedSpace;
            bool oppTrapped = opp.inCorner || StateEncoder.SpaceAlong(opp.pos, u, c.ringHalfSize) < trappedSpace;
            double roll = rng.NextDouble();

            // A loaded Heavy only fires on the very next decision; anything else in between cancels it,
            // so the pause is always immediately before the punch (a reliable tell).
            bool heavyReady = heavyLoaded;
            heavyLoaded = false;

            if (resetTicksLeft <= 0 && CurrentPhase == Phase.Reset) CurrentPhase = Phase.Stalk;
            if (CurrentPhase != Phase.Reset) CurrentPhase = inJabRange ? Phase.Engage : Phase.Stalk;

            // ---- Defense first (any phase) ----
            if (oppWindingUp && inJabRange && roll < p.dodgeChance && me.stamina >= c.dodgeStaminaCost)
                return Pick(FighterAction.Dodge, "random dodge");

            bool threatened = inJabRange && (oppWindingUp || opp.Phase(c) == AttackPhase.Active);
            if (threatened && roll < (lowHp ? p.blockWhenThreatenedLowHp : p.blockWhenThreatened))
                return Pick(FighterAction.Block, lowHp ? "low HP, block" : "threatened, block");

            // Out of gas -> take a breather.
            if (lowStamina && CurrentPhase != Phase.Reset) StartReset();

            // ---- RESET: back off and breathe, guard mostly down ----
            if (CurrentPhase == Phase.Reset)
            {
                if (trapped) return Pick(CircleTowardCenter(me, u), "reset: slip off the ropes");
                if (gap < 1.5f && roll < 0.45) return Pick(FighterAction.Back, "reset: back off");
                if (roll < 0.70) return Pick(Circle(), "reset: circle");
                if (roll < 0.85) return Pick(FighterAction.Idle, "reset: catch breath");
                return Pick(FighterAction.Block, "reset: guard up");
            }

            // ---- ENGAGE: a short burst, then reset ----
            if (CurrentPhase == Phase.Engage)
            {
                // The tell: it paused last decision, now the Heavy comes.
                if (heavyReady)
                {
                    return Punch(FighterAction.Heavy, "HEAVY (after the tell)");
                }
                if (trapped && roll < 0.30) return Pick(CircleTowardCenter(me, u), "engage: escape ropes");

                double r2 = rng.NextDouble();
                if (r2 < p.engageHesitate) return Pick(FighterAction.Idle, "engage: hesitate");
                if (r2 < p.engageHesitate + p.engageGuardUp) return Pick(FighterAction.Block, "engage: guard up");

                if (rng.NextDouble() < p.engageHeavyShare && me.stamina >= c.heavy.staminaCost)
                {
                    if (p.heavyTell)
                    {
                        heavyLoaded = true;
                        return Pick(FighterAction.Idle, "loading a heavy (tell)");
                    }
                    return Punch(FighterAction.Heavy, "engage: heavy");
                }
                return Punch(FighterAction.Jab, "engage: jab");
            }

            // ---- STALK: walk in with pauses, circle, sometimes cut off the ring ----
            if (trapped && roll < 0.70)
                return Pick(CircleTowardCenter(me, u), "stalk: escape the ropes");

            if (oppTrapped)
            {
                if (roll < 0.70) return Pick(FighterAction.Forward, "stalk: cut off the ring");
                if (roll < 0.90) return Pick(FighterAction.Idle, "stalk: size up (cornered target)");
                return Pick(Circle(), "stalk: circle");
            }

            if (gap > 2f && roll < p.stalkDash) return Pick(FighterAction.DashIn, "stalk: dash in");
            if (roll < p.stalkDash + p.stalkForward) return Pick(FighterAction.Forward, "stalk: step in");
            if (roll < p.stalkDash + p.stalkForward + p.stalkPause) return Pick(FighterAction.Idle, "stalk: size up");
            return Pick(Circle(), "stalk: circle");
        }

        private FighterAction Punch(FighterAction a, string reason)
        {
            punchesThisBurst++;
            if (punchesThisBurst >= burstTarget) StartReset();
            return Pick(a, reason + " (" + punchesThisBurst + "/" + burstTarget + ")");
        }

        private void StartReset()
        {
            CurrentPhase = Phase.Reset;
            resetTicksLeft = profile.resetMinTicks + rng.Next(Math.Max(1, profile.resetMaxTicks - profile.resetMinTicks + 1));
            heavyLoaded = false;
            NewBurst();
        }

        private void NewBurst()
        {
            punchesThisBurst = 0;
            burstTarget = profile.burstMinPunches + rng.Next(Math.Max(1, profile.burstMaxPunches - profile.burstMinPunches + 1));
        }

        /// <summary>Circle in the current direction, occasionally switching (so it doesn't jitter).</summary>
        private FighterAction Circle()
        {
            if (rng.NextDouble() < 0.15) circleLeft = !circleLeft;
            return circleLeft ? FighterAction.CircleLeft : FighterAction.CircleRight;
        }

        /// <summary>Circle in whichever direction leads back toward the centre of the ring.</summary>
        private FighterAction CircleTowardCenter(Fighter me, Vec2 u)
        {
            float side = Vec2.Dot(-me.pos, u.Left);
            circleLeft = side >= 0f;
            return circleLeft ? FighterAction.CircleLeft : FighterAction.CircleRight;
        }

        private FighterAction Pick(FighterAction a, string reason)
        {
            LastReason = reason;
            return a;
        }

        public void OnActionResult(FighterAction action, bool accepted) { }

        public CornerAction ChooseCorner(FightMatch match, int fighterIndex)
        {
            // New round: forget the old rhythm.
            CurrentPhase = Phase.Stalk;
            resetTicksLeft = 0;
            heavyLoaded = false;
            lastHp = -1f;
            NewBurst();
            Fighter me = match.sim.fighters[fighterIndex];
            return me.hp < match.config.maxHp * 0.5f ? CornerAction.PatchUp : CornerAction.CatchBreath;
        }
    }
}
