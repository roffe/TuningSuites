# Todo

Things asked for or decided on that aren't done yet. Bugs go in [KNOWN-BUGS.md](KNOWN-BUGS.md).

## File → Close file

There is no way to get back to "No file": the open bin stays until another one is opened, and with "Auto load last file on startup" it comes back after a restart (forum, silver2u, 2026-11-11: Firmware information kept showing a bin opened earlier).

Close the binary the way opening another ECU's file does (unsaved maps asked about, documents closed, the ECU connection let go), then clear `Settings.Lastfilename` as `MainWindowViewModel.CloseProject` does. Enabled on `HasFile`, next to Open file.

## T5 boost result viewer

T7 / T8's airmass result viewer for T5, showing boost (forum, EPG, 2026-11-15, mockup made from the T7 viewer: https://www.trionictuning.com/forum/viewtopic.php?p=170006#p170006; promised in https://www.trionictuning.com/forum/viewtopic.php?p=170007#p170007). T5Suite had nothing like it.

- Table in bar over rpm × throttle (`Tryck_mat!`, `Tryck_mat_a!` with "Car has automatic gearbox"; axes `Pwm_ind_rpm!`, `Pwm_ind_trot!`), the green → red scale, the MAP sensor factor as the dyno graph.
- A gear choice, as in the mockup: in 1st / 2nd the request is capped by `Regl_tryck_fgm!` / `Regl_tryck_sgm!` (manual) or `Regl_tryck_fgaut!` (automatic, 1st); T5.2 has a single `Regl_tryck_fga!`.
- Corner flags with a legend, as the T7 viewer: gear limit, temperature limit (`Max_regl_temp_1!` / `_2!` over `Max_regl_sp!`, limits in `Temp_max_regl!`), injector duty too high (`T5InjectionModel`, the dyno graph's model; the threshold a setting, default 85 %, promised in https://www.trionictuning.com/forum/viewtopic.php?p=170009#p170009).
- No EGT estimate, in the viewer or the dyno graph (asked for, declined in the same post): T5 has no calibrated exhaust temperature map like T7 / T8's `ExhaustCal.T_Lambda1Map`, and a made-up model breaks with any hardware change.
- Cells at or above the fuel cut (`Tryck_vakt_tab!`) red, as T5Suite's anomaly check (`CheckBoostRequestMapAgainstBoostLimiters`).
- Knock (`Apc_knock_tab!`) and what the turbo really makes can't be shown from a file; say so in the viewer's tip, not as a flag.
- Open: what `Overs_tab!` / `Overstid_tab!` (pressure peak, overboost time) do in the firmware.

Map facts and stock values: KB `trionic/t5/t5-boost-limits.md`.

## Realtime: warning limits per symbol

A value on the realtime panel changes colour when it goes past a limit the user sets for that symbol (forum, silver2u, 2026-11-05: https://www.trionictuning.com/forum/viewtopic.php?p=169840#p169840; promised in https://www.trionictuning.com/forum/viewtopic.php?p=169849#p169849). No "safe" default fits every car, so the limit is the user's own, empty = off.

- A low and a high warning per symbol, next to the display range (`RealtimeSymbol.Minimum` / `Maximum`, edited in `RealtimeSymbolWindow`) but separate from it, kept with the user's rows.
- Shows in the panel's grids and the Free logging grid (`FreeLoggingView`), every ECU.
- Asked for too, not promised: a mark on the panel while another tab is shown. Dashboards / gauge pages stay txlogger's. The view: SuiteApp's `AirmassResultView` with an `AirmassSuite` from the module, as T7 / T8.
