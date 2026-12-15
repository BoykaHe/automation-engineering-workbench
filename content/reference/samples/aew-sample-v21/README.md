# Read-only sample project (PLC part)

The Workbench opens this folder with `--sample` or the "Open sample project" button on the disconnected Project page.
It needs no TIA Portal: the sample is read-only, it is not your TIA project, and every write, attach, compile, download,
export and import is refused. [`sample.json`](sample.json) lists the device, the blocks, the derived tags and the
trace targets with the networks that write them.

## Licence and origin

MIT, as the rest of this repository. All files are SimaticML exports of the maintainer's own synthetic TIA Portal V21
projects. They contain no Siemens library blocks, no know-how-protected blocks and no customer data. The exports carry
no device configuration and no tag table, so the device name is a placeholder and the tags in `sample.json` are derived
from the global symbols the blocks access (no data types or addresses).

## Provenance

| File | Source fixture | Edits |
| --- | --- | --- |
| `blocks/OB_B2_Cyclic.xml` | `tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/SimaticSd/21-xml/OB_B2_Cyclic.xml` | None: original export bytes of project S42_B2_V21. |
| `blocks/FB_B2_Fbd.xml` | same folder, `FB_B2_Fbd.xml` | None. |
| `blocks/FB_B2_Fbd_DB.xml` | same folder, `FB_B2_Fbd_DB.xml` | None. |
| `blocks/FB_B2_Scl.xml` | same folder, `FB_B2_Scl.xml` | None. |
| `blocks/FC_B2_Calc.xml` | same folder, `FC_B2_Calc.xml` | None. |
| `blocks/DB_B2_Std.xml` | same folder, `DB_B2_Std.xml` | None. |
| `blocks/DB_B2_Io.xml` | same folder, `DB_B2_Io.xml` | None. |
| `blocks/UDT_B2_Point.xml` | same folder, `UDT_B2_Point.xml` | None. |
| `blocks/FC_CoilA.xml` | `tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/SimaticMl/21/FC_CoilA.xml` | Copied unchanged from the fixture, which adapts a real V21 export of project S42 (renamed block, assign coil wired to `DB_Out.Lamp`; see that folder's README). |
| `blocks/FC_CoilB.xml` | same fixture folder, `FC_CoilB.xml` | As `FC_CoilA.xml`. |
| `blocks/FC_Latch.xml` | same fixture folder, `FC_Latch.xml` | Copied unchanged; the fixture uses set and reset coils on `DB_Out.Latched`. |

The three adapted LAD functions keep the number of their source export (FC 4201) and write `DB_Out`, which has no
export here. A real PLC would renumber them; the sample keeps the fixture bytes so the trace and the ladder drawing
match the tested exports.
