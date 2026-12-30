# Intensity sequence ideas to try

These are candidate movement sequences for feeling out what “intensity” should mean in authored patterns. They are descriptions for short sample scripts, not a chosen formula or a claim about a measured physical response. Generate and try the variants with the same pattern shape where possible, then compare which changes feel meaningful.

## Keep these controls visible while comparing

- **Cadence:** full cycles per minute. With the current generator this is derived from full cycles and section duration.
- **Stroke range:** minimum and maximum position.
- **Envelope:** whether a section holds a level or increases/decreases it over time.
- **Pattern shape:** Triangle, Asymmetric cycle, or Slow at direction changes.

For the first comparisons, hold pattern shape and start phase constant. Use a 20 second section per sample, Triangle shape, and Pattern start mode. This makes cadence and range changes easier to compare.

## Sample sequences

### A.1 Cadence ladder, fixed range

Use the updated main configuration below. Each row is one adjacent 20 second section, with the same shape, phase, and stroke range.

| Stroke range | Section duration | Cycles in section | Approx. full cycles/min |
| --- | ---: | ---: | ---: |
| 0–90 | 20s | 3 | 9 |
| 0–90 | 20s | 5 | 15 |
| 0–90 | 20s | 8 | 24 |
| 0–90 | 20s | 11 | 33 |
| 0–90 | 20s | 15 | 45 |
| 0–90 | 20s | 20 | 60 |
| 0–90 | 20s | 25 | 75 |
| 0–90 | 20s | 32 | 96 |
| 0–90 | 20s | 40 | 120 |
| 0–90 | 20s | 45 | 135 |

At a 0–90 range, 45 cycles in 20 seconds is about 405 positions per second for a triangle wave, close to the noted 400 pps limit.

The source script also contains a 0–100 ladder with 20-second sections:

| Stroke range | Section duration | Cycles in section | Approx. full cycles/min |
| --- | ---: | ---: | ---: |
| 0–100 | 20s | 3 | 9 |
| 0–100 | 20s | 5 | 15 |
| 0–100 | 20s | 8 | 24 |
| 0–100 | 20s | 11 | 33 |
| 0–100 | 20s | 15 | 45 |
| 0–100 | 20s | 20 | 60 |
| 0–100 | 20s | 25 | 75 |
| 0–100 | 20s | 32 | 96 |
| 0–100 | 20s | 40 | 120 |

At 0–100, 40 cycles in 20 seconds is about 400 positions per second.

**Question:** Does “more intense” read clearly as faster movement when the stroke range stays the same?

**Answer:** Yes. This must definitely be a major part of the “intensity” definition.
- Anticipation of increased speed.
- Sample C stopped at its first two levels too. That suggests there may be a minimum speed below which the movement pauses at the endpoints. The 3-cycle stage in this sample also stops and waits at max/min positions.

### A.2. Longer sections, fixed range

The source script contains a 0–80 stroke range ladder with 30-second sections and these tested values:

| Stroke range | Section duration | Cycles in section | Approx. full cycles/min |
| --- | ---: | ---: | ---: |
| 0–80 | 30s | 3 | 6 |
| 0–80 | 30s | 5 | 10 |
| 0–80 | 30s | 8 | 16 |
| 0–80 | 30s | 11 | 22 |
| 0–80 | 30s | 15 | 30 |
| 0–80 | 30s | 20 | 40 |
| 0–80 | 30s | 25 | 50 |
| 0–80 | 30s | 32 | 64 |
| 0–80 | 30s | 40 | 80 |
| 0–80 | 30s | 50 | 100 |
| 0–80 | 30s | 62 | 124 |
| 0–80 | 30s | 74 | 148 |

At 0–80, 74 cycles in 30 seconds is about 395 positions per second.

**Notes from the source file:** The file uses the funscript action-point format, so cycle counts above are reconstructed from endpoint reversals and cadence is approximate from millisecond timestamps. The three tested blocks occur around 0–205s (0–90, 20s sections), 1384–1744s (0–80, 30s sections), and 2531–2711s (0–100, 20s sections). The initial same-position action at about 4.9s is the movie-introduction bypass; it is an alignment offset, not part of the low-cadence sample.

### B. Range ladder, fixed cadence

Make nine adjacent 20 second sections with 39 full cycles each. Keep Triangle shape and Pattern start mode for every section. Increase the stroke span through these ranges:

| Stage | Stroke range | Span | Section duration | Full cycles | Approx. cadence | Approx. movement speed |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 20–40 | 20 | 20s | 39 | 117 cycles/min | 78 positions/s |
| 2 | 15–45 | 30 | 20s | 39 | 117 cycles/min | 117 positions/s |
| 3 | 10–50 | 40 | 20s | 39 | 117 cycles/min | 156 positions/s |
| 4 | 5–55 | 50 | 20s | 39 | 117 cycles/min | 195 positions/s |
| 5 | 0–60 | 60 | 20s | 39 | 117 cycles/min | 234 positions/s |
| 6 | 0–70 | 70 | 20s | 39 | 117 cycles/min | 273 positions/s |
| 7 | 0–80 | 80 | 20s | 39 | 117 cycles/min | 312 positions/s |
| 8 | 0–90 | 90 | 20s | 39 | 117 cycles/min | 351 positions/s |
| 9 | 0–100 | 100 | 20s | 39 | 117 cycles/min | 390 positions/s |

Movement speed is estimated as `2 × full cycles × stroke span ÷ section duration`, so the widest stage comes close to the noted 400 positions/s limit while cycle cadence stays fixed. The source script uses 20 second sections and ranges 20–40, 10–70, and 0–100; this version keeps those endpoints and fills in intermediate spans. The script’s initial same-position action is a movie-introduction bypass, not part of the sample.

**Question:** Does a wider stroke feel more intense even though the cadence does not change? Is range useful as an intensity control, or should it remain a separate pattern setting?

**Answer:** Wider strokes feels more intense. This must also be part of the "intesnsity definition"
- Tactility means the physical sensation and the body's automatic reaction to the strokes. Psychological anticipation means the mood building before or during the stronger movement. These reinforce each other: either can work on its own, but together they create a much stronger, qualitatively different experience.
- Sample B's tactility was about the same as sample A's, but its psychological anticipation was less intense.
- Section duration seemed a bit too long; maybe 15 seconds would be good.

### C. Combined low / medium / high chapters

Create nine adjacent 30 second chapters. Keep Triangle shape and Pattern start mode constant, then increase both cadence and stroke span at each stage:

| Stage | Stroke range | Section duration | Cycles in section | Approx. full cycles/min | Approx. movement speed |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 · Low | 25–55 | 30s | 4 | 8 | 8 positions/s |
| 2 | 20–60 | 30s | 8 | 16 | 21 positions/s |
| 3 | 15–65 | 30s | 14 | 28 | 47 positions/s |
| 4 | 10–70 | 30s | 20 | 40 | 80 positions/s |
| 5 | 5–75 | 30s | 28 | 56 | 131 positions/s |
| 6 | 0–80 | 30s | 36 | 72 | 192 positions/s |
| 7 | 0–90 | 30s | 44 | 88 | 264 positions/s |
| 8 | 0–100 | 30s | 52 | 104 | 347 positions/s |
| 9 · Maximum | 0–100 | 30s | 60 | 120 | 400 positions/s |

Movement speed is estimated as `2 × full cycles × stroke span ÷ 30s`. The last stage reaches the noted 400 positions/s limit; keep the same shape and start phase throughout so the combined cadence-and-range increase is the main difference.

**Question:** Does changing cadence and range together make the stages feel like a clear build? Is it hard to tell which control caused each increase, and does reaching the maximum stage feel useful?

**Answer:** I could clearly notice that the stages were changing. It was not obvious whether cadence or range was responsible for the difference I felt. That is useful: if the two controls work together and their individual contributions are hard to separate, we can use both to create the desired effect.
- Combining cadence and range produced a stronger effect than changing either one alone. The two qualities reinforce each other, so the combined result is more than either control by itself.
- 30 second stages are too long.
- Try 15 second stages. A follow-up comparison could alternate which control increases at each stage, or gradually increase one while stepping the other, once gradual increase patterns are implemented.

### D. Increase / hold / decrease within one chapter

Use one 60 second chapter made from twelve adjacent 5 second sections. This approximates increase, hold, and decrease with discrete steps, so it can be authored without an Increase/Decrease pattern tool. Keep Triangle shape and Pattern start mode constant.

| Phase | Step | Duration | Cadence-only: cycles per 5s | Cadence-only: range | Range-only: cycles per 5s | Range-only: stroke range |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Increase | 1 | 5s | 4 (48 cycles/min) | 0–90 | 10 (120 cycles/min) | 20–40 |
| Increase | 2 | 5s | 6 (72 cycles/min) | 0–90 | 10 (120 cycles/min) | 10–50 |
| Increase | 3 | 5s | 8 (96 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–70 |
| Increase | 4 | 5s | 11 (132 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–100 |
| Hold | 1 | 5s | 11 (132 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–100 |
| Hold | 2 | 5s | 11 (132 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–100 |
| Hold | 3 | 5s | 11 (132 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–100 |
| Hold | 4 | 5s | 11 (132 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–100 |
| Decrease | 1 | 5s | 8 (96 cycles/min) | 0–90 | 10 (120 cycles/min) | 0–70 |
| Decrease | 2 | 5s | 6 (72 cycles/min) | 0–90 | 10 (120 cycles/min) | 5–55 |
| Decrease | 3 | 5s | 4 (48 cycles/min) | 0–90 | 10 (120 cycles/min) | 10–50 |
| Decrease | 4 | 5s | 2 (24 cycles/min) | 0–90 | 10 (120 cycles/min) | 20–40 |

The cadence-only version changes cycle count and keeps range fixed. The range-only version changes range and keeps cycle count fixed. Their high points are about 396 and 400 positions per second, respectively, using `2 × cycles × stroke span ÷ section duration`.

**Question:** Should Increase/Decrease mean changing cycle rate, stroke range, or a named intensity value that maps to both?

**Answer:** The range-only sample was much more efficient than the cadence-only sample. The range-only sequence held cadence at 120 cycles/min and changed stroke range; the cadence-only sequence held range at 0–90 and changed cadence from 48 to 132 cycles/min. Their calculated peak speeds are nearly the same (about 400 positions per second), so peak speed alone does not explain the difference in perceived effect. This result favors range as the more effective control in this comparison, while leaving open whether a combined intensity mapping could improve it further.
- The hold phase worked well. Duration is also a meaningful factor: a level should last long enough to register, but not so long that it loses its effect. The useful duration likely depends on the sequence and intensity, so it should be tested rather than fixed from this sample alone.

### E. Build with partial recovery

Try five 30 second chapters with target levels Low, Medium, Low-plus, High, and Maximum. Within each chapter, make a short increase at the beginning and then hold its target. Compare it with abrupt chapter-to-chapter steps.

**Question:** Does a build feel better as a smooth rise, as several distinct chapter levels, or as levels with recovery between them?

### F. Equal average, different shape

Make two 60 second sequences with the same chosen low and high endpoints. Sequence one ramps steadily from low to high. Sequence two alternates short rises and recoveries while reaching the same final high. Keep the overall cadence/range budget similar.

**Question:** Does the experience depend on the intensity path, not just the level at the chapter ends?

## Possible definitions to compare

1. **Cadence intensity:** intensity is primarily cycle rate; range stays independently adjustable.
2. **Range intensity:** intensity is primarily the movement span; cadence stays independently adjustable.
3. **Combined intensity:** an intensity level drives both cadence and range through a documented mapping.
4. **Envelope-only authoring:** users choose Increase, Hold, or Decrease over a chapter, while the app applies a selected cadence, range, or combined mapping.

Do not lock in a definition from the names alone. Produce the samples above, try them, and decide whether one control is sufficient or whether the editor should expose a named level plus separate advanced controls. A chapter-based script is authored around the section’s intended experience; it does not need to mirror visible movement in the video.
