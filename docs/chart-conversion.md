# Chart conversion

PenguinTools conversion behavior and compatibility rules. See [CLI usage](cli.md) for commands and configuration, [format references](formats/README.md) for file syntax, and [architecture](architecture.md#charts) for implementation structure.

## Formats and versions

| Input | Available outputs |
| ----- | ----------------- |
| MGXC, UGC | MGXC, UGC, C2S |
| C2S | MGXC, UGC |

MGXC versions above 4 and UGC versions above 9 fail with `diag.error.chart_version_too_new`; [option batches](cli.md#partial-option-batches) can continue with the supported inputs.

### Editor targets

Choose an output target for `chart convert` or `music extract` with `--editor-target`. The input format is detected independently.

| Target | Editor | Output |
| ------ | ------ | ------ |
| `auto` (default) | Official, with PenguinTools' existing approximations | MGXC v4 / UGC v9 |
| `standard` | Margrete 1.9, with compatibility checks | MGXC v4 / UGC v9 |
| `legacy` | Margrete 1.8, with compatibility checks | MGXC v2 / UGC v8 |
| `extended` | Giftia's modified Margrete | MGXC v4 / UGC v9 with custom extensions |

Only `extended` writes the extensions used by Giftia 2.4.0. Older Giftia charts may use MGXC v2 or UGC v8. Selecting `legacy` writes official Margrete 1.8 files without those extensions. Matching file versions alone do not guarantee compatibility.

For official input and C2S extraction, `auto` keeps the existing approximation and round-trip rules below. For recognized Giftia input it checks the official target before writing. Only Giftia lets you hide the SLIDE center line on individual segments. Margrete 1.9 lets you hide the center line for the entire SLIDE. Margrete 1.8 always shows it. Failed validation leaves the previous output intact.

Margrete 1.8 and 1.9 let you turn the count-in on or off. Giftia 2.4.0 also lets you set the number of clicks. The [UGC v8 and v9](formats/ugc.md#timing-and-flags) field `@CLKCNT` alone does not identify a Giftia chart. PenguinTools reads the separate `MGR_CLKCNT` marker only in recognized Giftia charts.

Both explicit official targets check for unsupported features such as zero-numerator meters, custom AIR colors and notes fully outside lanes 0–16. A directional AIR-HOLD can use MGXC when the requested UGC layout cannot represent its arrow. Margrete 1.8 only supports the X axis for AIR-CRUSH. Set **Axis Type** to **X Axis (Normal)** or choose Margrete 1.9 to keep the Y or Z axis. Manually placed AIR-CRUSH notes in older Giftia charts require **X Axis (Normal)** and an interval of 0. Conversion to C2S stops at unsupported legacy Bézier curves or manually placed AIR-CRUSH hits. Switching to a fixed interval may change the judgement count.

The format references describe the source specifications. Implementation coverage is determined by the parsers, writers, and their tests.

Saving MGXC or UGC in another folder updates media paths, including `#meta bg` and `#meta wall`, so they still point to the same files. Comments keep their line order. MGXC text over 65,535 UTF-8 bytes is shortened with a warning; characters are kept whole.

Use binary MGXC only. Do not use text MGXC: PenguinTools does not support it, and Margrete has deprecated it.

## Input compatibility

MGXC and UGC inputs use the official semantics of their declared versions, including older official versions. The reader recognizes Giftia data from MGXC extension fields, or from a UGC creator line for the modified 2.3+ series or explicit extension markers. A native 1.x creator takes precedence over inherited UGC comments. Conflicting creator declarations fail validation. Fixed-zero timing, EXFIELD, note colors and geometry alone never enable extensions. Only MGXC v4 with `xh32=1` uses signed 32-bit heights. Unmarked v4 ignores the reserved upper 16 bits. Keep original files when converting across editor families.

Invalid optional metadata (C2S statistics and BPM summaries, metronome settings, and `#meta` arguments) is skipped with a warning. Damaged encoded round-trip metadata also warns and falls back to native chart records. Output continues with a warning if round-trip metadata exceeds its 64 MiB decoded-size limit; values requiring the omitted metadata cannot be restored.

MGXC heights use `HSCL` (default 1) to convert to internal tenths. MGXC v4 limits rescaled heights to 0–360 when `HSCL` differs from 10, matching Margrete; its usual `HSCL=10` representation retains larger heights. Nonpositive, nonfinite, or unrepresentable scales fail with `diag.mgcrit.invalid_height_scale`.

C2S widths are normalized to 1–16 before paths and AIR parents are matched, so zero-width clipping points become one lane wide. In recognized Giftia MGXC and UGC input, notes narrower than one lane are widened with `diag.warn.note_width_adjusted`; zero-width SLIDE and AIR-SLIDE clipping points are kept.

MGXC round trips retain AIR-HOLD head and joint heights. C2S encodes AIR-HOLD with a custom height as a same-lane AIR-SLIDE with the original heights and action points.

C2S reads and writes `ASO`, `HHD`, and `HHX`, including AIR attachments. Conversion to MGXC or UGC reports an error because those formats have no equivalent notes.

C2S import reports invalid `PROGJUDGE_BPM`, `PROGJUDGE_AER`, and `TUTORIAL` values at their source lines. C2S export validates the quantized BPM timeline before writing, including a starting tempo, positive finite BPMs, and finite chart times.

UGC output uses `HIPRECISION` (internal heights 0–1295) and silently clamps unencodable heights, keeping their originals in validated metadata. Official MGXC outputs clamp heights to 0–65535 the same way; `extended` MGXC stores signed 32-bit heights.

UGC `SPDDEF`/`SPDFLD` relative note-speed definitions are retained when writing UGC and in MGXC metadata. Their playback effects are not reproduced by MGXC or C2S output; conversion reports `diag.warn.ugc_relative_speed_not_reproduced` when a non-default definition applies to a note. Unused definitions and lossless UGC saves do not produce this warning.

## Timing and coordinate origins

Editor BPM and speed input/output preserves native float32 rounding at timing and judgement thresholds. UGC numbers first use the native double interpretation. Editor output retains original higher precision values in metadata validated separately for each numeric group; editing a group's native values prevents its restoration.

Numeric values outside the supported range or precision are adjusted with `diag.warn.number_adjusted`, which reports the original and replacement values. Representable speeds, including 10000 and 100000, are preserved. Only when a speed cannot be represented, an excessive magnitude falls back to ±100000, `NaN` to 1, and a tiny nonzero value to ±1e-28. Keeping the sign avoids C2S treating a zero speed modifier differently. Unrepresentable large positive BPM falls back to 100000; other unrepresentable BPM uses 150. Unrepresentable audio offsets and preview positions use 0. Adjusted C2S source records are normalized before retaining round-trip metadata so the original unrepresentable values cannot reappear on export. Malformed numeric text in notes and timing events remains an error.

C2S files without `CLK_DEF` keep the metronome disabled during conversion.

For an MGXC/UGC chart with `sofs`/`SOFFSET` enabled, audio export inserts one measure of silence. Its length uses the initial time signature, independently of the manual audio offset.

C2S conversion shifts notes, long-note endpoints, speed intervals, and later tempo/meter events by that measure; the initial tempo and meter stay at tick zero. Speed intervals starting at zero remain active during the silence and extend to the shifted endpoint. Conversion diagnostic times refer to the source chart, before this shift; short-segment warnings are determined from the rounded C2S endpoints.

Only `extended` migrates a chart with an opening measure to a fixed zero origin. Notes and later events move one measure later, the audio offset increases by that measure, and SOFFSET is cleared. This preserves playback timing and prevents a second shift on reimport. Original editor targets keep the existing timing model. Giftia UGC v8 exports from 2.3.0–2.3.3 use fixed-width bars unless marked otherwise. UGC v9 uses musical bars.

C2S imports retain their coordinates even after edits invalidate saved snapshots. The C2S coordinate origin is retained in MGXC/UGC round-trip metadata.

For example, at an initial BPM of 120 with `SOFFSET` enabled, a 4/4 chart receives 2 seconds of opening silence; a 3/4 chart receives 1.5 seconds. Notes and later timing events move by the corresponding measure. The initial BPM and meter remain at the start, and the manual audio offset is applied independently.

Editor saves retain speed events after the last note and on unused timelines.

Overlapping C2S SLP/SFL/STP intervals become TIL speeds of `1 + Σ(speed − 1)` at each interval boundary. SLA placement includes generated AIR-CRUSH rungs as well as explicit note endpoints. C2S output assigns higher timeline IDs to nested objects when needed, copying their complete scroll curves without changing editor timelines. Conversion warns only when the resulting scroll curve differs, such as coincident objects with incompatible curves.

Overlapping DCM intervals use the first active nonzero speed in start-time order, retaining statement order for equal starts. Editor SPDMOD events follow that effective speed; unedited round trips retain the original intervals. Native editor `SPDMOD 0` can stop a note's scrolling, whereas C2S ignores `DCM 0`. C2S conversion reports `diag.warn.zero_note_speed_not_reproduced` when that zero modifier affects a note on a defined, nonzero TIL segment; MGXC and UGC saves preserve it without this warning.

UMIGURI ignores SPDMOD on a timeline without a TIL definition. Margrete can create this state by assigning notes to another timeline without adding scroll-speed events to that timeline, then setting a note-speed modifier. For MGXC and UGC input, C2S conversion reports `diag.warn.editor_undefined_timeline_speed` if a nonzero, nonunit modifier would become active in C2S and change a note's scrolling.

## Approximation and round trips

MGXC retains Bezier handles; UGC and C2S expand curves. Unsupported geometry, AIR colors, and meter changes are approximated with `diag.warn.editor_approximation`; original values are retained in checksum-validated metadata. The start of a SLIDE determines whether its center line is visible. In Giftia charts, the center line can appear or disappear partway through a SLIDE. C2S splits the SLIDE at each change and reports `diag.warn.c2s_segmented_slide_judgements`. The game treats each part as a separate SLIDE, so the judgement count may change. In-game judgement counts for these charts have not been verified.

Standalone AIR uses C2S `DEF` for the direction's default color, `PNK` for inverted upward arrows, and `GRN` for inverted downward arrows. AIR-HOLD and AIR-SLIDE use `PNK` for the inverted long note. When a leading AIR record is present, it controls the long note's inversion.

Saved C2S record order is restored only when it preserves paths and AIR relationships. C2S judgement totals are recalculated from the final emitted records, including accepted AIR attachments, `PROGJUDGE_AER`, and tutorial stop exclusions. Compressed round-trip metadata has a 64 MiB decoded-size limit.

AIR-CRUSH axes `N/Y/Z` map to C2S `DEF/AxisY/AxisZ`. The separate C2S `Trace` style uses default X-axis lines in MGXC/UGC, with the original attribute restored from validated metadata. Colors follow palette appearance, including `PNK → Y` and `VLT → B`.

MGXC stores EXTAP roles in validated metadata without repurposing native height fields. Giftia MGXC and UGC output also carries a compact marker in the native copyright field for independent EX taps that overlap a long-note head. This lets PenguinTools recover their `CHR` records after an extended editor save that keeps the format marker and copyright but drops the format-specific snapshot. Official output does not add this marker. The marker is hidden from the copyright text shown by PenguinTools. A change to the matching note group invalidates its saved roles and reports a warning; unrelated edits and title changes leave them intact. If the copyright field has no room for the marker, the writer reports that it could not save round-trip metadata.

In UGC output, PenguinTools retains original C2S roles in validated metadata. Title and author edits preserve restoration; note edits invalidate the affected group, including AIR attachments and EX coverage. Timing changes invalidate all note snapshots. Meters and SLA regions have separate checks, so unrelated note edits can preserve them.

Two examples illustrate which information survives edits:

- After C2S → MGXC, moving a note and converting back to C2S retains the edited position without inserting an additional opening measure, provided the origin metadata remains present.
- After C2S → UGC, unchanged speed events can restore their saved C2S intervals. Editing a speed or reordering events at the same position invalidates the matching snapshot, so conversion uses the edited events.
