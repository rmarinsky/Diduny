# Spelling data and libraries: licences

The Papuga typing engine on Windows uses these third-party parts (spec 13 sections 4.2 and 4.4, Q72, Q75). The About →
Licences page of the Windows app does not exist yet; when it does, it lists every entry below.

## Hunspell dictionaries (this folder)

From [LibreOffice/dictionaries](https://github.com/LibreOffice/dictionaries), pinned at commit
`79195b017e6d70151337856c59e7d13d311d6630` (2026-11-24). The files are the upstream bytes (`.gitattributes` turns
line-ending conversion off). Update them only together with this table.

| File | Upstream path | SHA-256 |
|---|---|---|
| `uk_UA.aff` | `uk_UA/uk_UA.aff` | `2219dd15e9802adebc45722c60943b1472640260491af38dd3e43b07e75585e6` |
| `uk_UA.dic` | `uk_UA/uk_UA.dic` | `2e5a9e67be63bdb089b3459addb5d71113319d13768e277bcae20f3cc1ad5a93` |
| `README_uk_UA.txt` | `uk_UA/README_uk_UA.txt` | `664436fee625b4a3e712483947d1711a2f467670f4c389bcf10abca2a564e1dc` |
| `en_US.aff` | `en/en_US.aff` | `e746c882dd6f303c2c46e7452804b9201115a6942cfeb15f18f8edf774d2e24e` |
| `en_US.dic` | `en/en_US.dic` | `f0b1a234bd178bdd01875b2a392a9647f888b8fe879f79c52aae62c2759b3647` |
| `README_en_US.txt` | `en/README_en_US.txt` | `168b4c01cb841f766a72f310b065c04d09cff46376c37a81d799593ce751c371` |

| Dictionary | Source | Licence |
|---|---|---|
| `uk_UA` | Based on [brown-uk/dict_uk](https://github.com/brown-uk/dict_uk); LibreOffice package by Andriy Rysin | **MPL 1.1** (README_uk_UA.txt) |
| `en_US` | SCOWL (Kevin Atkinson, wordlist.sourceforge.net), version 2020.12.07 | SCOWL copyright notice: permissive, BSD-like; the notice must ship with the files (README_en_US.txt, section "COPYRIGHT, SOURCES, and CREDITS") |

Both licences allow bundling the files in a closed-source app. MPL 1.1 asks that the dictionary files (and changes to
them) stay available as source: they are in this public repo unchanged. The LibreOffice `en/` folder also has a
`license.txt` (GPL 2): it covers the other parts of that extension (Lightproof grammar checker); the `en_US` dictionary
files are under the SCOWL notice above, so that file is not copied here [to confirm by Roman, Q75].

## WeCantSpell.Hunspell (NuGet)

`WeCantSpell.Hunspell` 7.0.1 (2025-11-30), [aarondandy/WeCantSpell.Hunspell](https://github.com/aarondandy/WeCantSpell.Hunspell):
a managed port of Hunspell. Licence inherited from Hunspell: **MPL 1.1 / GPL 2.0 / LGPL 2.1** (tri-licence; Diduny
uses it under MPL 1.1, unmodified, as a separate assembly).

## FrequencyWords lists (Mac data, embedded unchanged)

`frequency_en.txt` and `frequency_uk.txt` (Packages/PapugaKit/Sources/PapugaKit/Resources/FrequencyWords/): derived from
[hermitdave/FrequencyWords](https://github.com/hermitdave/FrequencyWords) at `525f9b5`, **filtered** by the macOS
dictionary. Licence **CC BY-SA 4.0**; attribution and the change note are in that folder's `NOTICE.md`, which Core
also embeds. `frequency_uk_supplement.txt` is project data with no upstream licence.

## Open points for Roman

- Q72: confirm option A (bundled Hunspell) as the authority for en and uk.
- Q75: About → Licences must list FrequencyWords (source, CC BY-SA 4.0, "filtered"), the two Hunspell dictionaries and
  WeCantSpell.Hunspell.
