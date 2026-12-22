# Known bugs

Found checking the TxSuite user manuals (roffe/TrionicDocumentation) against the code, 2026-10-20. Not fixed yet; the manuals describe what the code does today, so a fix here needs the manual text updated too.

## T7: Verify checksum with Auto update checksum on fixes silently and says all matched

`T7Module.VerifyChecksumAsync` (T7App/ViewModels/T7Module.cs:62-66) passes `Settings.AutoChecksum` as `autocorrect` to `ChecksumT7.VerifyChecksum` (Trionic/TrionicCANLib/Checksum/ChecksumT7.cs:73-79). With it on, a wrong checksum is corrected without asking and the result is Ok, so the user gets "Checksums verified and all matched!" for a file that didn't match. Only with it off it asks "Checksums did not verify ok, do you want to recalculate and update the checksums?".
The doc comment above it (T7Module.cs:61, "with AutoChecksum a mismatch offers to recalculate") has it backwards.
Fix: say that it was corrected when it was, and fix the comment.

## Settings: the Adapter and Serial speed tooltips name the wrong adapters

TxSuite/Views/TxSettingsWindow.axaml:146 (Adapter) lists "OBDLink SX, Just4Trionic or SLCAN" and leaves out ELM327.
TxSuite/Views/TxSettingsWindow.axaml:156 (Serial speed) says the OBDLink SX is switched to this speed, but Serial speed only shows and is only used for ELM327, Just4Trionic and SLCAN (`EcuWorker.NeedsBaudrate`, SuiteCore/EcuWorker.cs:21); the OBDLink SX / EX never get it.
Fix: the tooltips, e.g. Serial speed "the speed of the serial connection to an ELM327 or a Just4Trionic. SLCAN adapters always use 3000000 baud."

## T5: Upload SRAM to ECU does nothing without a connection

`OnUploadSram` (TxSuite/Views/MainView.T5.cs:154) returns on `!Vm.IsConnected` without a word, while Get SRAM snapshot says "A canbus connection is needed to create a SRAM snapshot".
Fix: the same kind of message.

## T8: Clear in Fault codes does nothing on a code that isn't a P code

`T8Module.ClearFaultCodeAsync` (T8App/ViewModels/T8Module.Ecu.cs:139) returns null for anything not starting with "P", silently. On a P code it clears every code in the ECU (the library can only clear them all).
Fix: tell the user, or let Clear clear all from any selection since that is what it does anyway.

## T8: typo in the recover question

T8App/ViewModels/T8Module.Ecu.cs:74: "do you which to attempt to recover the ECU?" should be "wish".

## T5: Autotune fuel only takes a wideband through a symbol

T5RealtimeViewModel (T5App/ViewModels/T5RealtimeViewModel.cs:339) needs `UseWidebandLambda` (wideband through a symbol); a wideband on a com port doesn't count. T7 takes either (`AfrMaps.CannotStart`, T7Core/AfrMaps.cs:140: `UseWidebandLambda || UseDigitalWidebandLambda`).
Decide: was that T5Suite's behaviour (then it stays, documented) or should T5 take the com port wideband like T7.

## Status bar: "File access OK" sometimes sits away from the right edge

After a file opens, the right panel of the status bar sometimes keeps the width of the hidden progress text, so "File access OK" ends up about 90 px from the right edge. Comes and goes between runs. T7AppTest's `ScreenshotsManuals` re-measures that panel after opening the file so the screenshots come out the same every time; the layout itself isn't fixed.

## T7: the status bar never shows the checksum

T5 and T8 set the status bar's checksum field on open and on Verify checksum (T5App/ViewModels/T5Module.cs:201, T8App/ViewModels/T8Module.cs:90); T7 doesn't (no `OnOpenedAsync` in T7Module, `EcuModule.OnOpenedAsync` is a no-op), its Verify checksum answers in a message box only. Maybe deliberate (T7Suite did it that way), check before changing; the manual currently says T7 shows no checksum there.

## Tests: T5AppTest leaves stock bins in its output folder

T5AppTest's `PartNumberList` test leaves stock bins in `T5AppTest/bin/Release/net10.0/Binaries/T5`. A Screenshots run after the full suite then has "File > Compare to original file" in `palette-commands.png`. Delete that folder before `generate.sh T5`, or make the test clean up after itself.

## Not a bug: the VIN decoder screenshot

Stock bin 5168646 carries the placeholder VIN YS300000000000000, so `docs/screenshots/t7/vin-decoder.png` decodes as "Unknown" with a checksum error. A nicer picture needs the test to type a real VIN.
