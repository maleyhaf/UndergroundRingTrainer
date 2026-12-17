# 🥊 Rookie AI — Design & Behavior Reference

Companion to the PDD (`pdd_updated.md`, §3 "Pre-Training Behavior"). Describes the rule-based fallback brain as implemented in the Milestone 0 greybox, including 2D ring movement and the **beginner fight rhythm** (Nov 2026 update).

* **Code:** `Assets/Scripts/Input/RookieAI.cs` (pace settings: `RookieProfile`)
* **Type:** Hand-written rules + randomness. **No machine learning.**
* **Implements:** `IInputSource`, so it presses the same 11 buttons as the player and, later, the ML brain

---

# 1. 🎯 Purpose

The Rookie AI is the brain a fighter uses **before any training data exists**. It does three jobs:

1. **Makes the game playable from minute one.** A brand-new fighter already fights back.
2. **Is the baseline personality.** The ML fighter starts as this Rookie and gradually turns into a copy of the player's training.
3. **Is the greybox opponent.** In Milestone 0 it controls the grey fighter, and it can also control the player's side (Tab = AI vs AI).

## Design Goal: Readable, Not Relentless
A first-time player has to be able to **keep up**, **see what it's doing**, and **spot what to teach**. So the Rookie:
* **Reacts slower than the player:** it decides every **0.2s** (a beginner's reaction time); the player's inputs act every tick
* **Fights in a rhythm:** size up → short burst → back off, instead of non-stop pressure
* **Telegraphs its big punch:** it always pauses right before a Heavy
* **Throws single punches:** no automatic combos

---

# 2. 🥁 The Fight Rhythm (Three Phases)

```
   STALK  ──(gets in range)──▶  ENGAGE  ──(1–3 punches thrown, or got hit)──▶  RESET  ──(0.75–1.7s)──▶  STALK
 walk in, pause,               short burst,                                   back off, circle,
 size you up                   pause before Heavy                             catch breath
```

| Phase | When | What it does |
|---|---|---|
| **STALK** | Out of range | Walks in, often stopping to "size you up"; circles; rarely dashes |
| **ENGAGE** | In Jab range | Throws a **burst of 1–3 punches** (random each time), sometimes hesitates or raises its guard. Before a Heavy it **pauses for one decision (the tell)** |
| **RESET** | After a burst, after getting hit (60% chance), or when low on stamina | Backs off / circles / catches its breath for **0.75–1.7 seconds**, **guard mostly down**. Still blocks or dodges if you attack it |

Defense (block / dodge when threatened) works in **every** phase, so it never feels completely passive.

The current phase is shown in the **F1 overlay**, e.g. `AI [RESET]: CircleLeft (reset: circle)`.

---

# 3. ⏱️ How It Decides

* **Decision rate:** every `profile.decisionInterval` ticks (default **12 ticks = 0.2s**). Between decisions it keeps holding the same button.
* **Single punches:** once a punch has started, it lets go of the button, so a landed jab does not chain into a combo (`chainCombos = false`).
* **Rolls:** each decision rolls one random number for movement/defense, plus a second one for what to do in a burst. Because rules share rolls, the real odds depend on the situation (see §5).
* **Sticky circling:** it keeps circling the same way and only switches 15% of the time, so circling looks smooth and deliberate.
* **Deterministic:** randomness comes from a seeded `System.Random`.
* **New round:** the rhythm resets when the round starts (back to STALK).

## What It Looks At

| Input | Definition |
|---|---|
| `gap` | Space between the two bodies (distance between centres minus body width) |
| `inJabRange` | `gap ≤ jab.reach` (0.9 units) |
| `lowHp` | Own HP below **35%** of max |
| `lowStamina` | Own stamina below **15** |
| `oppWindingUp` | Opponent is in the **startup** frames of an attack |
| `threatened` | In Jab range **and** the opponent is in startup **or active** frames |
| `trapped` | In a corner, **or** less than **1.0 unit** of room behind it before the ropes |
| `oppTrapped` | The same test for the opponent |
| Got hit | Its HP dropped since the last tick (can trigger RESET) |

---

# 4. 📋 Rules (Checked in Order — First Match Wins)

### Any phase: defense
| Condition | Action | Chance |
|---|---|---|
| Opponent winding up, in range, enough stamina | **Dodge** | 12% |
| Threatened | **Block** | 30% (65% at low HP), cumulative with the dodge roll |
| Low stamina | → switch to **RESET** | always |

### RESET
| Condition | Action | Chance |
|---|---|---|
| Trapped | **Circle toward the centre** | always |
| Close (gap < 1.5) | **Back** off | 45% |
| | **Circle** | 25% (70% if not close) |
| | **Idle** (catch breath) | 15% |
| | **Block** (guard up) | 15% |

### ENGAGE (in Jab range, not resetting)
| Condition | Action | Chance |
|---|---|---|
| Paused last decision for a Heavy | **Heavy** (the tell pays off) | always |
| Trapped | **Circle toward the centre** | 30% |
| | **Idle** (hesitate) | 25% |
| | **Block** (guard up) | 15% |
| | **Punch:** Heavy 18% of punches (→ pause first), Jab otherwise | 60% |
| Burst count reached (1–3 punches) | → switch to **RESET** | |

### STALK (out of range, not resetting)
| Condition | Action | Chance |
|---|---|---|
| Trapped | **Circle toward the centre** | 70% |
| Opponent trapped | **Forward** 70% / **Idle** 20% / **Circle** 10% (walk them down, slowly) | |
| Far away (gap > 2) | **Dash In** | 3% |
| | **Forward** (step in) | 45% |
| | **Idle** (size up) | 30% |
| | **Circle** | 22% |

"Circle toward the centre" picks Circle Left or Circle Right, whichever side the ring centre is on, so circling carries it off the ropes.

### Corner Break
* HP below **50%** → **Patch Up** (+12 HP); otherwise → **Catch Breath** (full stamina)

---

# 5. 📊 Measured Pace (Rookie vs Rookie, 200 fights)

| | Old Rookie (before Nov 14) | **Current Rookie** |
|---|---|---|
| Decision rate | every 0.1s | **every 0.2s** |
| Punches per minute (per fighter) | 80 | **34** |
| Time standing still (sizing up / breathing) | 7% | **21%** |
| Average fight length | 63s (always KO in round 1–2) | **~140s** (often reaches round 3) |
| Combos | automatic up to 3 hits | **single punches** |
| Heavy tell | none | **always** |

Fights still end by KO (the Rookies don't defend well enough to go the distance), but now in the 90–240s range the PDD targets.

---

# 6. 🎓 Teaching Openings (What a Player Can Learn From It)

The Rookie is deliberately **readable**. Each habit below is a clear opening a player can exploit in Show mode, then teach their fighter:

| Rookie habit | How to see it | What to teach your fighter |
|---|---|---|
| **Pauses right before every Heavy** | It stops dead in range for a beat | *Dodge on the pause, then punish in the Counter Window* |
| **Backs off after every burst, guard mostly down** | It steps back / circles after 1–3 punches | *Follow it out and land free jabs during its reset* |
| **Turns slowly while blocking** | Guard bar stays pointed at where you were | *Circle around the guard, land an Angle Hit* |
| **Sizes you up before stepping in** | It stops just outside range | *Step in first and jab, steal the initiative* |
| **Escapes the ropes toward the centre** | Always circles toward the open side | *Cut off that side and keep it trapped* |
| **Never combos** | Single punches only | *Block one punch, then counter right away* |

These line up with the gym's teaching table (PDD §6.9). Once the ML brain exists, a fighter that learned these habits should **visibly beat the Rookie**, which is the "Beat the Rookie" check below.

---

# 7. 🩹 Other Known Weaknesses

* **Weak dodging:** only 12% when you wind up, so a Heavy from just outside Jab range often lands.
* **Doesn't hunt angles itself:** its circling is random, so it rarely gets around your guard.
* **Never punishes on purpose:** it doesn't use the Counter Window deliberately.
* **No round or scorecard awareness:** it fights the same way whether it's winning or losing.

---

# 8. 🎛️ Tuning the Pace (Live, in the Inspector)

Select the `GreyboxGame` object while playing and open **Rookie Profile**. Both Rookies (opponent, and your side in AI-vs-AI) share it, and changes apply immediately.

| Setting | Default | Effect |
|---|---|---|
| `decisionInterval` | 12 (0.2s) | Reaction time. Lower = faster, harder |
| `stalkForward` / `stalkPause` / `stalkCircle` / `stalkDash` | 0.45 / 0.30 / 0.22 / 0.03 | How patiently it approaches |
| `burstMinPunches` / `burstMaxPunches` | 1 / 3 | Length of each attack burst |
| `engageHeavyShare` | 0.18 | Share of punches that are Heavies |
| `engageHesitate` / `engageGuardUp` | 0.25 / 0.15 | How often it holds back in range |
| `resetMinTicks` / `resetMaxTicks` | 45 / 100 (0.75–1.7s) | Length of its breather |
| `resetOnHitChance` | 0.6 | How often getting hit makes it back off |
| `dodgeChance` | 0.12 | Dodge rate vs. wind-ups |
| `blockWhenThreatened` / `…LowHp` | 0.30 / 0.65 | Defensiveness |
| `heavyTell` | on | The pause before a Heavy |
| `chainCombos` | off | On = keeps holding punches, so hits chain into combos |

**Quick difficulty presets** (suggested):
* **Easier:** `decisionInterval` 15, `burstMaxPunches` 2, `resetMaxTicks` 140
* **Harder:** `decisionInterval` 8, `burstMaxPunches` 4, `resetMinTicks` 25, `heavyTell` off, `chainCombos` on

Shared `FightConfig` knobs also matter: `turnRateBlock` and `blockArcDegrees` (how exposed its turtling is), `circleSpeed`, `ropeZone`, and the move frame data.

---

# 9. 📝 Design Notes & Open Questions

* **"Beat the Rookie" check.** The trained fighter starts as this Rookie and has to visibly outgrow it, or players won't feel their training mattered (PDD §15). Once the ML brain exists, measure trained-vs-Rookie win rates and ring metrics. If training doesn't clearly win, make the Rookie easier.
* **Profiles = sparring archetypes (PDD §6.4).** `RookieProfile` already holds the pace knobs; the gym's three sim opponents can be saved profiles:
  * **Aggressive rusher:** short resets, long bursts, combos on, no Heavy tell
  * **Defensive counter:** long resets, high guard and dodge, deliberate counters
  * **Balanced fighter:** the current Rookie
* **Ring-position Drills.** Two simple variants make good Drill opponents: one that runs (always circles away, for "Cut off the ring") and one that pins you (always walks forward, for "Escape the corner").
* **Difficulty curve.** Arena opponents can scale up through profiles: faster reactions, no tells, combos, shorter resets, so later fights demand better-trained fighters.
* **Archetype bias (PDD §3).** Aggressive and Defensive recruits could start from different Rookie profiles, giving each new fighter a distinct baseline personality.
