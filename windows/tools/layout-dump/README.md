# layout-dump

Writes `shared/papuga/layouts/<KLID>.json`: what `ToUnicodeEx` types for every scan code × (none, Shift, AltGr,
Shift+AltGr), and the dead-key compositions. Spec 13 sections 1.3 and 18.2.

Core reads the files with `Typing/Papuga/Data/LayoutSnapshot`, so the corpus tests run with the real Windows maps on
any OS. The probing is the same as `Diduny.Win.Native/Input/KeyboardLayouts.cs`: keep the two in step.

```powershell
# from windows/; default KLIDs 00000409 00020422 00000422, default output shared/papuga/layouts
dotnet run --project tools/layout-dump
dotnet run --project tools/layout-dump -- <output-dir> <klid> [<klid> ...]
```

The tool loads a layout with `LoadKeyboardLayout(KLF_NOTELLSHELL)` without activating it, and unloads it again when it
was not loaded before. It does not change the user's layout list. It is not in `Diduny.Win.sln`.
