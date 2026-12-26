# Intensity sequence ideas to try

These are candidate movement sequences for feeling out what “intensity” should mean in authored patterns. They are descriptions for short sample scripts, not a chosen formula or a claim about a measured physical response. Generate and try the variants with the same pattern shape where possible, then compare which changes feel meaningful.

## Keep these controls visible while comparing

- **Cadence:** full cycles per minute. With the current generator this is derived from full cycles and section duration.
- **Stroke range:** minimum and maximum position.
- **Envelope:** whether a section holds a level or increases/decreases it over time.
- **Pattern shape:** Triangle, Asymmetric cycle, or Slow at direction changes.

For the first comparisons, hold pattern shape and start phase constant. Use a 20 second section per sample, Triangle shape, and Pattern start mode. This makes cadence and range changes easier to compare.

## Sample sequences

### A. Cadence ladder, fixed range

Make four adjacent 20 second sections with the same 20–80 range and cycle counts of 3, 5, 8, and 11. That is approximately 9, 15, 24, and 33 full cycles per minute.

Corrections: 
- Use range: 0-90,
- Cycle count: 3, 5, 8, 11, 15, 20, 25, 32, 40, 45.
- That makes 9, 15, 24, 33, 45, 75, 96, 120, 135 full cycles per minute
- We stop at 45 because this makes ~400pps (max speed for The handy)

**Question:** Does “more intense” read clearly as faster movement when the stroke range stays the same?

### B. Range ladder, fixed cadence

Make three adjacent 20 second sections with 8 full cycles each. Use ranges 40–60, 20–80, and 0–100.

**Question:** Does a wider stroke feel more intense even though the cadence does not change? Is range useful as an intensity control, or should it remain a separate pattern setting?

### C. Combined low / medium / high chapters

Create three 30 second chapters with these candidate settings:

| Chapter | Cycles | Approx. cadence | Range |
| --- | ---: | ---: | ---: |
| Low | 4 | 8 cycles/min | 35–65 |
| Medium | 8 | 16 cycles/min | 20–80 |
| High | 12 | 24 cycles/min | 0–100 |

**Question:** Does changing cadence and range together make chapter labels intuitive, or is it hard to tell which control caused the difference?

### D. Increase / hold / decrease within one chapter

Use one 60 second chapter divided into three 20 second portions: increase from the low candidate toward the high candidate, hold the high candidate, then decrease toward the low candidate. Try the same direction with cadence-only and range-only changes.

**Question:** Should Increase/Decrease mean changing cycle rate, stroke range, or a named intensity value that maps to both?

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
