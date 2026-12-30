# Chapter-based intensity patterns

Status: sequence exploration started. Updated: 2026-12-25.

Issue: [#101](https://github.com/JamesCase2563/ScriptSyncPilot/issues/101). Parent product area: [FunscriptEditor GUI improvements #58](https://github.com/JamesCase2563/ScriptSyncPilot/issues/58). Related umbrella idea: [Multiple Tracks and Project Format #37](https://github.com/JamesCase2563/ScriptSyncPilot/issues/37).

Affected project: ScriptSyncPilot.FunscriptEditor. Reuse Common's PatternGenerator, PatternInsertionPlan, Funscript, and ActionHistory where appropriate.

The initial intensity sequence sketches are in [INTENSITY-SEQUENCE-IDEAS.md](INTENSITY-SEQUENCE-IDEAS.md). They compare cadence, stroke range, and combined mappings without selecting one definition in advance.

## Scope

Read chapter metadata from a loaded movie and use chapter sections to author Funscript movement patterns with a deliberate intensity level or envelope. Generated movement may express a build or recovery that is independent of visible motion. Keep the output as a standard funscript and use the current edit/history and pattern conflict behavior.

## Milestones

### M1 - Define intensity through sample sequences

- [x] Write candidate sequence descriptions to compare cadence, stroke range, and combined intensity.
- [ ] Generate and try representative samples; record which control changes feel meaningful.
- [ ] Choose and document the default intensity definition, scale, and Increase/Decrease behavior.

### M2 - Read and expose movie chapters

- [ ] Identify chapter metadata support in the current mpv IPC boundary and add the smallest editor-facing read path.
- [ ] Publish chapter names and start/end boundaries for the loaded movie; clear or replace them when the movie changes.
- [ ] Handle videos without chapters and malformed/unavailable chapter metadata clearly.

### M3 - Chapter intensity and pattern authoring

- [ ] Let authors assign chapter-level intensity targets or patterns.
- [ ] Add steady, Increase, and Decrease behavior to pattern generation using the selected intensity definition.
- [ ] Preview chapter interval and generated movement before application.
- [ ] Apply through the session edit/history path and preserve Stop/Replace/Merge conflict behavior.

### M4 - Verification and documentation

- [ ] Test chapter loading, missing metadata, intensity ramps, boundaries, conflicts, and one-step undo.
- [ ] Verify generated files remain valid standard funscripts and describe chapter-authored behavior clearly.
- [ ] Update FunscriptEditor architecture/backlog context as appropriate and archive the work folder at closeout.
