## Phase 10E — 最終GUI受入試験 (2026-12-06, GUI部分実施・全体未完了)

- 指示書 `renewal/instructions` @ `16ad06a852aa61ab6d140f2e0a07ed98c3f18c5b` を参照専用で確認。作業基準 `renewal/develop` @ `abb4ef256cbed8d18a37d6fdd9ae9a915acdf6df`。同一Windowsアカウント・既存worktree・SDK 10.0.404を継続。
- **受入モード起動**: Phase10E FDD `C:\Users\e1399\.codex\toolchains\phase10e-artifacts\fdd\FavGCalSchedulerClone.App.exe`を`--acceptance-root`/`--acceptance-id`付きで起動。PID 15096、root `C:\Users\e1399\AppData\Local\Temp\FavGCalSchedulerClone-acceptance-3b7a4556022e4235912144d7657e40a9`。初期化画面に`(受入試験)`が表示され、root内のcalendar.db/tokens/localappdataは専用領域に作られた。通常app process PID 8136 (`E:\data\...`)は存在を確認しただけで操作していない。実OAuth JSON/token/通常AppData・DBは使用していない。manual syncやAPI操作は行わず、実Googleアクセスは対象外。
- **画面確認済み**: 起動・表示・空DB初期状態・通知監視の起動表示・合成予定の作成/保存と月/週/日表示への反映。Computer Useで一時アクセシビリティ取得エラーとなった後、画面点灯を受けて別窓IDを再取得し、合成ToDo「Phase10E合成ToDo」の作成・完了、予定「Phase10E合成予定」の件名編集・保存、検索で編集後予定が1件返ることを確認。スクリーンショットで右paneと検索結果を確認した。同期操作/API接続は行っていない。
- **Computer Use制約と再開**: 最初は`Accessibility state unavailable for window 132262`等が続いた。画面点灯後、GUI inventoryから一時ダイアログwindow IDを選び直すと、合成ToDo作成/編集や予定編集、検索の追加確認が可能になった。一部のmain-window AXは引き続き不安定で、GUI試験を全件完了できたわけではない。最後に前景が別アプリへ切り替わったため、それ以上のGUI操作はしなかった。FDD process/rootは残存し、終了操作は未確認。通常版へは触れていない。
- **未実施**: ToDoの更新/削除/複製、予定の複製/移動/Undo/削除、繰り返しseries/例外GUI、201件超検索/ページ/取消、drag、通知popup/snooze/音、tray/IPC/二重起動/終了/再起動、CSV/ICS/FavSchedule import/export/cancel、キーボード/UIA詳細、DPI/IME/high-contrast、FDD終了確認、SCD起動・終了。OS設定変更なし。これらが残るため最終GUI受入は合格ではなく**部分実施/未完了**。
- **開始前のD1検査で見つけた修正**: `ResolveSeriesMasterAsync`のin-memory remote recurring ID検索がCalendarIdで絞られず、別calendarの同ID masterを返す事象を合成テストで再現 (期待`local-master`、実際`foreign-master`)。親ID/remote ID両方のin-memory検索にselected calendar条件を追加。独立GPT-6 Luna Low reviewにHigh/Medium指摘なし。追加回帰pass。
- **suite中に見つけたfixture不具合**: `CalendarCsvServiceTests.ImportCsvAsync_SavesImportedEventsAsDirty`がMainViewModelのバックグラウンド処理をdrainせず一時calendar.dbを削除し、solution同時実行時に共有file IOExceptionを再現。`finally`で`StopAndDrainForShutdownAsync`を待つよう修正。初回solution DebugはApp 1037/1038 pass・1 failure (cleanup)、Core 555/555 pass。対象test Release 1/1、修正後App単独Windows Debug/Release各1038/1038 pass・0 failure/skip。独立reviewは終了順・初期化後のfixture注入・専用fixture境界にHigh/Mediumなし。最終try/finally調整後の対象regressionをRelease 1/1再実行。
- **最終コード検証**: Windows App Debug/Release 1038/1038各成功。Core Debug 555/555は同じsolution実行で成功。Release solution build 0 errors、既知NU1510 ProtectedData warning 1件。TRXはApp Debug `C:\Users\e1399\.codex\toolchains\phase10e-results\app-debug\windows-app-debug.trx`、Release `...\app-release\windows-app-release.trx`。初回solution同時実行TRXは同一ファイル名を共有し上書き警告が出たため、最終根拠に使わず。
- **FDD/SCD**: 変更後コードでrelease scriptから再発行。出力 `C:\Users\e1399\.codex\toolchains\phase10e-artifacts\{fdd,scd}`、checksum全レコード実ファイル照合成功。FDD 65 payload/66 records、manifest `9E8DCF908C58DB780757DD644B681BB850F0C9DEC328F24E91A68D3D57F4B799`、SHA256SUMS `F2C5D45486C611C454FF1EE177B1391C50C541C6D09BC6CBE9C46F439F4B16EA`。SCD 522 payload/523 records、manifest `22CA3C827FB49068E4494934EE97434899BDF5A35DCF8C8E4F1127ECE5295761`、SHA256SUMS `F78A8B330CACB771FF051E1D6586B51D2BF9EED9E7DEB85C96319A8A91213A83`。FDD apphost SHA256 `178F49FB72D48AD45D900B8C17999CF3E092E860E1F9F83F75030B32A38471D4`。FDDのみGUI起動、SCDは未起動。App LICENSEは引き続き未宣言。アーティファクトとTRXはrepository外。
- **最終判定**: コードと自動検証は合格、独立差分reviewにHigh/Mediumなし。GUI受入全体は一部GUI操作は再開できたが、未実施項目が残るため部分実施で未完了。ChatGPT最終レビュー待ちで停止し、実運用移行/実OAuth/API/既存データ接続/Actionsは行わない。

---
# Phase 10 Windows受入結果・ローカル引継ぎ

## Phase 10F — カレンダー/編集画面の省スペース化 (2026-12-06)

- 指示書 `renewal/instructions` @ `73d461e30e08def8726fa622027aa86be97eeb7f` を参照専用で確認。作業開始基準 `renewal/develop` @ `22a3701090d4f4500a795cba41eae472eb24547c`。同一WindowsユーザーとPhase 10 worktree (`C:\Users\e1399\.codex\worktrees\phase10-favgcal\repo`)、隔離SDK 10.0.404を継続。使用モデル GPT-6 Luna Low。独立reviewもGPT-6 Luna Low。
- **変更**: `MainWindow.xaml` のWrapPanel toolbarを単段固定ToolBarTrayへ変更。月/週/日、今日、前後期間、期間表示、予定/ToDo作成、検索入力/実行を常時表示し、前年/翌年、検索中止/クリア、同期/同期センター、右pane切替をoverflowへ配置。検索入力幅を128 (最小96) に調整、Command/keyboard/Automation name/ToolTipを保持。`ScheduleEditorDialog.cs` 上部Gridは幅900物理単位以上で開始/終了時間を1.45*:1*の左側、アラームを右側に配置し、それ未満で縦積みに切替。UI要素とReminderListEditorは再生成せず位置だけ変更。
- **実画面**: acceptance FDD `C:\Users\e1399\.codex\toolchains\phase10f-final-artifacts\fdd\FavGCalSchedulerClone.App.exe` (PID 6852) を起動。隔離root `C:\Users\e1399\AppData\Local\Temp\FavGCalSchedulerClone-acceptance-d09d017c6e2c4f77ae27110ad4dfe5ef`。ウィンドウ複数条件で確認: 通常表示 capture 1167x714 px、拡大capture 1536x820 px、狭幅capture 947x714 px。3条件ともtoolbarは1段で、主要操作は狭幅でも表示、低頻度操作はoverflow内から参照可能。編集ダイアログcapture 931x570 pxでは時間左/アラーム右、596x571 pxでは縦積みで時間/アラーム/詳細と登録/取消をスクロール操作可能。Windows DPI/DIP scaleは独立測定しておらず、キャプチャpixel値をDIP値とはみなさない。合成タイトル入力は保存前に破棄し、DBに予定を作成していない。acceptance mode表示を確認。通常版process/DB/settings/OAuth/APIには接続していない。
- **独立review**: 別担当GPT-6 Luna Lowでtoolbar visibility/accessibility、responsive breakpoint、editor threshold/resize handling、test/fixture cleanupを確認。Medium breakpoint 980が画面workareaと合いにくい指摘は900へ変更して再確認し解消。Highのうち狭幅で主操作が1段表示されることは実画面で確認したが、reviewerが指定した960 DIPでの証拠はDPI/DIPを測れておらず未解消扱い。独立reviewで残るLowは、幅を測るGUI自動assertがなく、現状のサイズ確認が手動である点。同期テストfixtureに後から足したshutdown drain 1行は独立review者による再確認を受けず、失敗原因と対象差分をメイン側で再確認した。
- **自動テスト**: `dotnet test FavGCalSchedulerClone.Tests\FavGCalSchedulerClone.Tests.csproj -c Release --no-restore --nologo -m:1` 最終試行はApp 1037 pass / 2 fail / 0 skip / 1039 total。1件は`MainViewModelViewModeTests.Navigation_ReturningToCachedMonthResumesInterruptedSnapshotPrefetchWithoutRebuildingWindow`の5秒resume hook timeout、もう1件は`JapaneseHolidayServiceTests.UpdateFromOfficialSourceAsync_DecodesShiftJisAndWritesTheLocalOverride`のupdate=false。実装差分で触れた機能ではなく、どちらもtargeted再実行は1/1成功。前者はprefetch hookがキャンセル/再開を継ぐタイミング依存、後者はfake Http handlerを使う独立fixtureで、失敗時loggerがnullのため捕捉exceptionは不明。原因が完全確定しないため全体suite greenとは報告しない。Release全体の前試行ではTemp directory cleanup時にGoogle Calendar backup restoreの`.lease`競合が発生。`SyncOperationGateTests`の当該ViewModelを終了時drainする変更後、そのtestは1/1成功。UI layout regression testsはfull suiteに含み成功。既知build warning `NU1510` (ProtectedData package reference) 1件。
- **配布物**: final FDD/SCDは今回のUI製品コードで生成 (テストfixtureのみその後変更)。win-x64、FDD 65 payload/66 checksum records、SCD 522 payload/523 records。全checksum一致、release manifest/license fixture test成功、unknown NuGet license 0、アプリlicense未宣言。FDDはGUI起動確認済み、SCDはchecksum検査のみで起動せず。FDD manifest SHA256 `A3BF6C7F332E4B51D839A5C69BBFCE7E03D18428200F3EA2879FC97EB121D79F`、SHA256SUMS `6BFCD37AF56B7E114266BC50B3DB89FAA1F6323B68DA6DE193953369129FED87`。SCD manifest SHA256 `461855D7AAD75A40C8EBAA9A8A9619912A06D03AC0D5DD8656D879E328109901`、SHA256SUMS `30E325D55A61E5927169E516DE4EC84DD7694590E0600389E104B7EB1AD9E5C8`。TRX/output/artifactsはrepository外。
- **完了範囲**: toolbar/editor layout変更、実画面を複数幅で確認、関連自動テスト/配布物検証を実施。Phase 10E残GUI項目はPhase 10F中に開始/空状態/overflow/editorの表示を追加確認したが、全GUI受入項目は完了扱いにしない。レビューHigh (960 DIP画面証拠) を閉じるためのDPI/DIP実測、レビューLow (寸法自動assert)、実OAuth/Google Calendar、通常版、実データ、SCD起動、完全green全suiteは未実施。GitHub Actions起動なし、実運用移行なし。Phase 10F差分を `renewal/develop` へcommit/push後、ChatGPT最終レビュー待ちで停止する。

## Phase 10D — 繰り返しシリーズのカレンダー間移動・最終重点レビュー (2026-12-06)

- 指示書 `renewal/instructions` @ `18c98b7c7ecaf1de76eed517e4357b81f7d0f722` を参照専用で確認。作業開始時 `renewal/develop` / remote `fb5115949897d6623a7b41f52a270b4363cba061`、同一Windowsアカウント/worktreeを継続。GUI、Computer Use、FDD/SCD起動、実OAuth/API、実ユーザーデータは不使用。
- **D1修正**: 別calendarへ移動する際、移動先masterへ全active/deleted例外の元発生日をEXDATEとして追加。active exceptionはstandalone予定としてstable create intent付きで作成、deleted exceptionは作らず、source tombstoneはリモート状態に応じ同期またはローカルatomic削除。生成結果をAPI resource数だけでなくRecurrenceExpansionServiceの発生一覧 (日時/終了/題名) で比較。例外を含むanchor/timezone/date-form変更は副作用前に説明付きで拒否。
- **Undo/再試行**: synced/unsynced masterと例外で移動後の同期状態をpreflightし、不確定なremote outcomeでは無変更のままUndo拒否。確定後のUndoはsource masterを再作成し、deleted exceptionはEXDATEで削除状態を保ち、active exceptionはsource recurring parentへリンクした例外として再作成し、再作成masterの生成occurrenceを解決・更新する。source deletionがremote master配下instanceも消した場合のexception 404は冪等完了扱い。通常予定のconditional delete 404処理は従来どおり失敗保持。
- **calendar境界/開始前同期**: `LoadSeriesEventsAsync`へcalendar IDを渡して、local/remote parent IDの一致だけで他calendarの例外を混ぜない。local-only series moveはmasterと例外のdestination create intentを作成し、undo後のscheduleを合成同期で照合。
- **recurrence format修正**: TZID付きEXDATE一覧へ例外日時を加えるとき、そのTZIDの壁時計時刻として追加し、既存UTC/浮動/DATE形式を尊重。既存EXDATE各行を横断して重複を避ける。DST、DATE、既存COUNT/UNTIL/RDATE/EXDATEの保持とactual expansionをテスト。
- **不具合/テスト経過**: 初回重点7件中6成功、local-only Undoの同期確定判定1件失敗。原因は未同期exceptionがatomic hard-deleteされるケースを、synced tombstone必須と誤判定していたこと。状態別preflight/再構成を修正。テスト失敗から、同クラスのsynthetic DB lease drain漏れ、通常予定404処理への過剰拡張、TZID/RDATEの誤った期待も検出。fixture drainを追加、通常予定404の変更を撤回、fake/期待値を対象API意味に合わせた。全suite ReleaseではSearchEventListTestsのcleanupでlease raceを2件再現したため、当該fixtureもMainViewModelを追跡してdrain後に一時ディレクトリを削除するよう修正。未確定移動のUndo拒否は意図したfail-closed挙動を無変更assertで確認。
- **独立レビュー**: GPT-6 Luna Low。11コード/テストファイルの変更行と同期/undo/recurrence call pathを独立確認。旧High指摘 (削除済み発生はUndoで復活すべきという見立て) は仕様誤読として撤回。Undoのexception create-intent制約違反Highを除去し、親master後のPushRecurrenceException経路を確認。最終レビュー完了: 対象変更行と関連経路を独立確認し、最終High/Medium指摘なし。
- **D2受入mode spot-review**: AppPaths/起動引数/通常・受入mutex/pipe/DI/read-only wrapper/合成testを確認。通常modeのprofile path/scope/mutexは保持、受入modeは新規かつ現在ユーザーtemp直下・ID結合のrootだけを許し、既存root・alias/reparseを拒否。書込APIはfakeでfail-closed。これは同一Windowsユーザー内のデータ保存先分離であり、別ユーザー相当のOS security sandbox/ACL境界ではない。実ネット/GUIは未確認・対象外。
- **最終検証結果**: .NET SDK 10.0.404 / Windows x64。Windows Debug 1037/1037、Windows Release 1037/1037、Core Debug 555/555、Core Release 555/555 (全て0 failed/0 skipped)。Release solution build成功 (0 errors; NU1510 ProtectedData warning 1件)。`Test-ReleaseLicenseMetadata.ps1` pass。FDD/SCDを最終製品コードから再生成し、manifest SHA256とSHA256SUMS各行をpayload全件で照合: FDD 65 payload/66 checksum records、manifest `40CD72EA4174C7F50C5455727310FB13A02494985B1FD8C9B575D30BEE63DCE1`、SHA256SUMS `5C53A50C65BDE0BEFB7249AB163E958D396E7686708F9C3D65010A7D478FDDD4`; SCD 522 payload/523 checksum records、manifest `DAA038A600BFCC4976707ACB8A7CD288A3B092DBC4DD3FCFF15C605E027C749E`、SHA256SUMS `A73CA6A47BA43A470DFDDC61E4FB9D492A4C56AE0D9DA41CD648DD5B29F2D45E`。unknown license metadataは両方0。App licenseは未宣言。FDD runtime frameworkは`Microsoft.NETCore.App`/`Microsoft.WindowsDesktop.App` external、SCDは両runtime bundled。artifactにcredential名のfileなし。`publish`を一時利用し、存在しなかったことを確認してから専用toolchainsへ移動。配布物は起動していない。TRXは `C:\Users\e1399\.codex\toolchains\phase10d-results\`、artifactは `C:\Users\e1399\.codex\toolchains\phase10d-artifacts\{fdd,scd}\` に隔離し、repositoryへ入れない。
- **未実施/次段階**: GUI/画面操作、Windows Desktop実画面、DPAPI実導線、UI Automation、通知/tray/DPI/IME/high-contrast、配布exe起動、実OAuth/Googleは対象外。GUI受入は以下の手順を別承認後に実施し、本Phaseでは開始しない。

### GUI受入を再開する際の実行準備 (今回は実行禁止)

1. 実行対象は専用profileではなく今回のユーザーアカウントの合成acceptance mode。アプリ実行中の同名processがあれば停止/操作せず、別途安全を確認する。
2. acceptance CLIは `FavGCalSchedulerClone.App.exe --acceptance-root=<%TEMP%直下の新規 FavGCalSchedulerClone-acceptance-{GUID:N}> --acceptance-id=<同じGUID>`。既存rootは拒否される。まず合成DBと表示を確認し、秘密/OAuth client JSONは指定しない。
3. GUI確認順: 起動時に通常profileのDB/token/settings/holiday/window placementを読まない → 空DB画面 → 合成予定/ToDo作成・検索 → active/deleted exceptionを含むcalendar移動・Undo・再起動 → notification/tray/IPC → DPI/IME/high contrast → 終了後にacceptance rootだけを手動確認。OAuth/Google接続は読み取りscopeでも別承認まで行わない。
4. 配布物候補はisolated FDD/SCDの `FavGCalSchedulerClone.App.exe`。GUI受入を別途承認した後に実行する正確な例 (受入root/IDは毎回新規生成):

```powershell
$acceptanceId = [guid]::NewGuid().ToString('N')
$acceptanceRoot = Join-Path $env:TEMP "FavGCalSchedulerClone-acceptance-$acceptanceId"
& 'C:\Users\e1399\.codex\toolchains\phase10d-artifacts\fdd\FavGCalSchedulerClone.App.exe' `
  "--acceptance-root=$acceptanceRoot" `
  "--acceptance-id=$acceptanceId"
```

   SCD候補は `C:\Users\e1399\.codex\toolchains\phase10d-artifacts\scd\FavGCalSchedulerClone.App.exe`。今回はどちらも起動せず。実OAuth/Google接続と実データ利用は別承認まで行わない。

## Phase 10C — Windows failure resolution (2026-12-06)

- 指示書 `renewal/instructions` @ `df6e4efc30106de2a99f2199886815d0b9d7e219` を参照専用で確認。作業branch `renewal/develop`、開始remote基準 `144173e9626957d77731919adb8234a4451de19b`。Phase 10B未コミット変更を保全した同一worktree/Windowsアカウントを継続使用。
- UI/Computer Use、GUI操作、配布物起動、実OAuth/Google APIは今回の指示どおり未実施。ユーザーが配置したOAuth client JSONは開かず、内容も読まず、copy/log/commitしない。既存Chrome画面は操作していない。テストfakeからの外部Google接続を遮断。
- 直近初回TRXは1030件中999 pass/31 fail/0 skip。`PHASE_10C_FAILURE_DISPOSITION.csv` に31件それぞれの失敗、原因、修正、最終結果を記録。主な原因は古いsource/UI/workflow期待、fixtureのprimary identity不足、fixture cleanup前のbackground lease drain不足、テスト時の実Google client既定生成、同期fake/時間依存期待だった。既存契約に反する期待値は現行仕様に合わせ、製品欠陥は製品側で修正。無効化・skip・成功扱いの握り潰しなし。
- importerの回帰fixtureが実Google API clientを実生成しcalendar listを呼ぶ構成だったため、OAuth error画面を開く原因を特定。合成API fakeへ差し替え、importer suite 40/40成功を確認。実OAuthを実行していない。添付画面に見えるGoogle `401 invalid_client` は認証失敗であり、受入合格ではない。
- High独立レビュー指摘: 全繰り返しシリーズを別calendarへ移す際、例外予定の移動先作成intentがなく、旧リモート例外のtombstone/移動先予定生成が保証されない。旧予定をdelete tombstoneとして維持し、新IDのstandalone eventとstable create intentをatomic保存し、Undo対象IDへ含めるよう修正。synthetic fake API testで旧series/exception削除、移動先series/standalone exception作成、recurrence属性除去を確認。独立再レビューで前指摘解消、新規指摘なし。
- Windows test結果: SDK 10.0.404 (isolated DOTNET_ROOT/PATH)、Windows x64 / Windows Desktop runtime 10.0.15。Debug Windows suite 1032/1032 pass, 0 fail, 0 skip; Core.Tests Debug 555/555 pass。Release solution build成功 (NU1510 warning 1件)、Core.Tests Release 555/555、Windows Release suite 1032/1032 pass, 0 fail, 0 skip。TRXは `C:\Users\e1399\.codex\toolchains\phase10c-results\phase10c-windows-debug-resume.trx` と `phase10c-windows-release-final.trx` に隔離保存。
- 受入全体の証跡は自動テスト・配布構造確認まで。FDD 65 payload files / SCD 522 payload files、checksum recordsは各payload+manifest。`Test-ReleaseLicenseMetadata.ps1` はpass。manifest / SHA256SUMS.txt SHA-256: FDD `AC9AF54575A2013BDA8FC14E376A3AD11237187D0AAD9128FA397CFD6A75805E` / `8A61B5EB1AF1A914422B09A39D4138C86940A743255A33D9118A795E52280B8B`、SCD `E2D3C37157E54BC8ADEFC4BC83071B9C4CD54941CAB643F69C81E0299A075BF4` / `10871352FD02C5246C3D289856BF364DB5DB622C8DD71A273165EAE988E7C5FF`。app自身のLICENSE未宣言のため公開・配布権利判断は未了。
- NuGet NU1510は`FavGCalSchedulerClone.App.csproj` およびWPF temporary projectで`System.Security.Cryptography.ProtectedData`について出力される。SDKがframework経由で自動参照可能と警告するが依存削除はせず、既存暗号化互換を優先して残した。Release build 0 errors。残存警告は記録して継続。
- Windows application/test runnerはAppPaths acceptance opt-in / temp root / namespaced IPC / Google write-denial boundaryを合成テストで検証した。通常モード既存scope/pathは維持。実profileのGUI起動、DPAPIの実画面導線、Windows ACLを別ユーザーで拒否する試験、DPI/IME/high-contrast/通知/tray/UIA実画面、FDD/SCD exe起動は未実施。これらはGUIまたは実資格情報を必要とし、今回は明示対象外/別承認待ち。
- 初回31失敗と後続fixture cleanup不具合を `PHASE_10C_FAILURE_DISPOSITION.csv` に個別記録。TRXおよびFDD/SCDは専用toolchains内に保持し、repoへ入れない。生成物と実データ/secretなし。GUI、実OAuth/API、FDD/SCD起動は未実施。Actions、PR、main、instructions branch、実運用移行なし。コミット・push後のremote SHAは本節末尾へ追記する。
- 完了記録: 成果commit `73183dc7a0509702eee56171f78be436c749898a` を `renewal/develop` へpushし、remote SHA一致を確認。作業tree clean。push commit messageに `[skip ci]` を含め、GitHub Actions workflowは実行しない措置を取った。


- 実施日: 2026-12-06 (Asia/Tokyo)
- Phase 10初回結果: `renewal/develop` @ `9eae42041e8a9b5d90973c7c583a72ca457f1ff2`。下記W0〜W6はPhase 10A時点の証跡で明示的に更新した項目を除き初回所見の履歴。最新状態はPhase 10A追記を優先。
- 指示書: `renewal/instructions` @ `278827b03513c5386912e0281ad7e63a0188a4ec` (参照のみ)
- 対象branch/SHA: `renewal/develop` @ `9eae42041e8a9b5d90973c7c583a72ca457f1ff2`
- 判定 (Phase 10初回): **未完了。Windows合成profile受入未成立。** Phase 10A進捗と最新判定は後段の追記を参照。実運用移行なし。
- 実Google Calendar/API/OAuth、実client_secret、実token、既存DB/予定、既存アプリ起動、GitHub Actionsは使用していない。


## Phase 10A追記 (2026-12-06)

- 指示書: `renewal/instructions` @ `1ca090a07cfa5f15623eac3c88fa97574396fa66` (参照のみ)。前回基準 `renewal/develop` @ `bb25c95833e63ab9554f3e699ff8520797ff4093`。
- 最新製品/管理ブランチSHA: `renewal/develop` @ `cad4aef4b42df511cf912a9d8bad0991f5df102d` (Windows apphost attribution fix)。
- SDK 10.0.404 ZIPは公式metadata掲載SHA-512 `330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee` と一致。新規専用toolchainsディレクトリへ展開し、system SDK/PATH/registryは変更なし。
- `dotnet restore .\\FavGCalSchedulerClone.sln`: exit 0。`dotnet build .\\FavGCalSchedulerClone.sln --configuration Release --no-restore`: exit 0、2 NU1510 warnings/0 errors。Windows全自動testは、専用profileがなくAppPaths隔離を保証できないため未実施。
- I-060をWindows FDD発行時に実再現。SDKがhost packを同梱するWindows restoreではassetsからhost pack downloadDependencyが抜ける。fix `cad4aef` でSDK KnownAppHostPackのexact版をNuGet `PackageDownload`し、既存ライセンス解決経路へ渡す。PowerShell fixture red→green。独立reviewerは変更3ファイルを確認し指摘なし。
- FDD/SCD Windows publishは修正後成功し、実ファイルに対するmanifest・SHA256SUMS全件検証pass。生成物は別々の新規worktree内にのみ保持し、アプリ起動・公開は未実施。FDD 65/66、SCD 522/523、NuGet attribution UNKNOWN 0、apphost pack 10.0.15 license/notice 2 each。binary hash は逐次build時刻に依存するため、記載manifest SHAを当該生成物の照合値として扱う。
- ただし現在のログオンprofileはアプリの通常 `%APPDATA%` / `%LOCALAPPDATA%` と同一であり、同名アプリprocessも稼働中と検出したため触れず、アプリ・tests・FDD/SCD成果物は起動しない。W2/W3は未実施。従ってW0安全ゲート未達、Phase 10全体は**未完了**。
- 必要操作: (1) 破棄可能VMまたは専用標準Windows test accountで別GUI sessionへログオン、(2) そのprofileでSDK 10.0.404/WindowsDesktop 10.0 runtime/PowerShell 7を利用可能にする (現在のSDKは他profileからのアクセス未確認、ACL緩和はせず必要なら専用profile内へ公式hash照合のうえ取得)、(3) test sessionをCodex操作可能にする。準備後W0を再確認しW1 tests、W2、W3、FDD/SCD起動を続行する。

## W0 — Windows・隔離安全ゲート

- Windows 10.0.26300 x64上のPowerShell 7.7.0を確認。環境はDell G3 3590、HypervisorPresent=True。これだけでは破棄可能VMであることやsnapshot復元可能性は証明できない。
- 初期checkoutは `main` @ `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、作業tree clean。originをfetchし、指定基準SHAと一致する `origin/renewal/develop` を確認後、隔離worktree のbranch `renewal/develop` を基準SHAから作成。初期SHAは指定値と一致。
- AppPathsは現在のWindowsユーザーの `%APPDATA%\FavGCalSchedulerClone` (calendar.db/tokens) と `%LOCALAPPDATA%\FavGCalSchedulerClone` (祝日/配置設定) を使用する。実profileと異なる専用profileでないためアプリを起動していない。環境変数だけの差し替えでは隔離としない。
- Phase 10初回ではSDK 10.0.404なし。Phase 10AでMicrosoft公式release metadataのwin-x64 ZIPをSHA-512照合し、既存system SDK/PATH/registryを変更せず、専用Codex toolchains内へ展開。SDK 10.0.404 / runtimeとWindowsDesktop runtime 10.0.15を確認。solution restore exit 0、Release build exit 0、2 warnings (NU1510) / 0 errors。
- Phase 10初回時点では既存アプリprocessは検出されなかった。その後Phase 10Aの再確認では同名processを検出したため触れていない。単一起動mutex `Local\FavGCalSchedulerClone.SingleInstance` とIPC境界の安全確認が済むまで起動しない。
- 既存checkoutには触れず、合成テスト用に別worktreeのみ作成。アプリ、既存設定、profile、OAuth、ユーザーデータに変更なし。

## W1 — Windows Release build / 全自動テスト

- Windows solution Release buildはPhase 10Aで成功 (SDK 10.0.404)。全自動testとrestore crash probeは**未実施**。solution testsが実profileでAppPathsを解決し得る一方、専用Windows profile/破棄VMが未確認のため実行していない。
- restore/build/test、TRX、project別pass/fail/skip、Windows test assembly実行数は未取得。Cloud Core 544 passやcross-buildをWindows結果として流用しない。
- restore crash probe Debug/Release Windows試験も未実施。

## W2 — データ保全・同期・認証境界

- **未実施 (Windows runtime/隔離環境不足)**。合成DB/別profile、Windows ACL/mutex/file-share、DPAPI CurrentUser、fake APIのUI接続を実行していない。既存OAuth/DBには接触していない。
- Cloudで既に確認されたI-058/I-059などを再試験したとは扱わない。

## W3 — GUI/操作性/通知

- **未実施 (安全なGUI profileなし)**。WPF、UIA、通知、tray/IPC、DPI、IME、高コントラスト、DST、検索ページ、import/export等の画面操作・撮影をしていない。画面成功を主張しない。

## W4 — FDD/SCD Windows配布物

- `pwsh -NoProfile -File .\scripts\tests\Test-ReleaseLicenseMetadata.ps1`: **成功** (`Release license metadata fixtures passed.`)。実行対象SHAは指定基準SHA、合成NuGet/license fixtureのみ。
- Phase 10初回ではSDK 10.0.404がなく、FDD/SCD Windows生成物の確認なし。Phase 10Aで別worktreeにてFDD/SCD生成・manifest/hash/runtime/license照合まで成功したが、隔離profile未確認のため起動は未実施。既存 `publish` 出力は変更していない。

## W5 — 修正・再検証

- W4発行中にI-060 (Windows apphost pack downloadDependencyがないとpublish後のlicense stepが失敗)を再現。原因調査後、SDK KnownAppHostPackからexact versionを取りPackageDownloadでNuGet attribution sourceを取得する最小修正を追加。synthetic PS regression fixture red→green、FDD/SCD実発行とmanifest/checksum再照合を実行。独立reviewerはCritical/Important/Minor指摘なし。
- 既知のI-044 (未再現候補) とI-052 (低優先改善) は変更なし。

## W6 — 記録・次段階

- 管理資料のPhase 10結果、受入手順の状態、最新プロジェクト状態、coverage inventoryを更新。実績と未実施を分離。
- Release tooling差分を独立review済み。今回の製品変更はPowerShell配布scriptとその合成fixtureのみ。管理文書差分はcommit前に再確認。
- 必要なユーザー操作を以下へまとめる。操作完了後は同一worktree/基準から再開し、profile解決先を起動前に実確認する。

### 再開時に必要なユーザー操作

1. アプリの通常profileと完全に分離した、破棄可能なWindows VM snapshot (推奨) または専用Windows test accountを準備し、既存profileをアプリに渡さない。VM/accountの削除やOS設定変更は本作業で行わない。
2. VM/profile内に .NET SDK 10.0.404とWindows Desktop runtime 10.0系、PowerShell 7以上が使える状態を用意する。system-wide installが必要ならユーザーが実施する。
3. WPF GUIを表示できるデスクトップセッションを用意する。high contrast/DPI変更はその隔離profile内でのみ行う。

準備後の作業: 実際の `Environment.GetFolderPath` の解決先とmutex/IPC境界を確認し、合成データだけを置いてW1からW6まで継続。全必須項目の証拠が揃うまで最終受入は未完了。実運用への移行、通常profileでの起動、実OAuth/Calendar、既存DB移行、main反映、配布公開は別承認待ち。

## 実施環境・利用ツール

- PowerShell: 7.7.0; Windows x64 build 10.0.26300; system SDK 8.0.412/9.0.313 unchanged; verified isolated SDK 10.0.404/runtime 10.0.15.
- Superpowers実使用: `using-superpowers`, `using-git-worktrees`, `executing-plans`, `systematic-debugging`, `test-driven-development`, `requesting-code-review`, `verification-before-completion` を適用。Release toolingの独立レビューをGPT-6 Luna Lowを明示指定したsubagentに委任し、変更3ファイルにCritical/Important/Minor actionable findingなし。
- メイン実行のモデル/推論強度はホストから独立照会できず、実効設定を確認不能。subagentはGPT-6 Luna Lowを明示指定して独立reviewに使用。
- GitHub Actions禁止を守るため、commit `[skip ci]` とpush `ci.skip` を使用する。main・instructions・候補branch変更、PR/merge/release/publishはしない。
## Phase 10G–10H 統合結果 (2026-12-08)

### 範囲と判定

- 指示ブランチ `renewal/instructions` SHA `873e9659e7d580940bdd6af0b3a7165a59ce45c0`。作業ブランチ `renewal/develop`、開始SHA `ff4b7f7aac2fb58b1d3ea904f496a5309f09afa1`。指示ブランチは参照のみ。
- ChatGPTレビューCR-01～CR-06を原因調査し、下記の製品/テスト修正を実施。仕様改善SP-01～SP-10は全て不採用とし、機能拡張を追加していない。
- 結果: 自動テスト・ビルド・配布物検査は完了。独立レビュー完了。GUI受入は受入モードFDDの起動画面のみ観察でき、ウィンドウアクティブ化失敗により入力操作およびSCD起動は未完了。Phase全体の最終GUI受入完了とは扱わない。

### CR調査と対応

| 指摘 | 根本原因/対応 | 回帰検証 |
|---|---|---|
| CR-01 | 初回同期前に移動編集すると既存PendingBindingを再生成し、同一イベントIDに重複create intentを挿入しようとしていた。atomic writerで同一OperationId/Markerを保ち、payload/calendar/revision/ticksを同一SQLite transactionで更新、CASを適用。 | 初回sync前の複数回移動、Undo、安定ID/markerを検証する回帰群を実行。 |
| CR-02 | 生成された繰り返し発生回の別カレンダー移動が共通move経路を通らず、元series EXDATE/宛先intentを作成していなかった。元masterを抑止し、宛先へ独立予定+intentを作成、Undo snapshotを元例外/masterを含む形へ修正。 | 生成回および保存済み例外(同期済/未同期)の移動・Undo synthetic regression。 |
| CR-03 | hard deleteの状態履歴を2行に限定し、複数Confirmed履歴を未確定競合として誤拒否していた。全履歴を状態で判断し、Confirmedはsoft-deleteと履歴保持、OutcomeUnknown等は安全側で保持。 | 複数ConfirmedとConfirmed+OutcomeUnknownの履歴パターン。 |
| CR-04 | 静的holidayイベント購読がVM shutdown後も残り得た。shutdown drainで購読解除。holiday handlerはsubscriber例外を個別捕捉し、永続化成功をlistener失敗でfalseにしない。 | 例外handlerと後続subscriberを含むholiday回帰、VM drain tests。 |
| CR-05 | 2分後リマインダー試験予定が通常保存intentを通らず、dirty予定のままで同期対象にならなかった。既存mapper/create-intent経路を利用。 | 試験予定のPendingBindingとUndoでintent削除を検証。 |
| CR-06 | prefetchのflaky test barrierがthread poolを同期ブロックし、ViewModel fixtureのshutdown drain/file lease cleanupが成功時に偏っていた。async barrierとfinallyでrelease/drain、blocked SynchronizationContextをdrain中にpumpする修正。 | cached prefetch testを3回、ViewMode 59件、SyncGate 10件。 |

### 検証証跡

- Windows App Debug full: 1047 passed, 0 failed, 0 skipped; TRX `%USERPROFILE%\.codex\toolchains\phase10g-results\app-debug-final.trx`。
- Windows App Release full: 1047 passed, 0 failed, 0 skipped; TRX `%USERPROFILE%\.codex\toolchains\phase10g-results\app-release-final.trx`。
- Core Debug full: 555 passed, 0 failed, 0 skipped; Core Release full: 555 passed, 0 failed, 0 skipped。TRXは同results folder内。
- Targeted suites: Calendar move/Undo CR regressions 18/18、ViewMode 59/59、SyncOperationGate 10/10、JapaneseHolidayService 5/5。cached prefetch flaky targetは連続3回全て成功。
- Release buildは完了。既存NU1510 `ProtectedData` redundant package警告1件を確認。GitHub Actionsは起動していない。
- 独立reviewer `phase10gh_review` (GPT-6 Luna Low)、初回および追加変更後の2回。差分、CR-02経路、async barrier/fixture cleanupを確認し、Critical/High/Medium指摘なし。GUI/API/テスト実行は担当外。

### FDD/SCD検査

- 出力先 `%USERPROFILE%\.codex\toolchains\phase10g-artifacts\fdd` / `scd` (repo外)。既存release scriptとmetadata scriptを使い、出力先のみ隔離先に変更して両方生成。通常アプリや保存先には触れていない。
- FDD: payload 65、checksum records 66、manifest mismatch 0、unknown NuGet license 0、アプリlicense未宣言。exe SHA256 `B437B1CF7385409944536272496980FF72580986AC0DDCB6B13E69936A880F3B`。要求runtimeは.NET 10 + Windows Desktop Runtime。
- SCD: payload 522、checksum records 523、manifest mismatch 0、unknown NuGet license 0、アプリlicense未宣言、.NET 10.0.15 Windows Desktop同梱。exe SHA256はFDDと同一。
- NU1510警告は残存。実配布・ライセンス権確認・実運用移行はしていない。

### GUIと安全境界

- SCD起動と合成root使用の前段として、FDDを新規GUIDのacceptance rootで起動。process PID 23032、root `C:\Users\e1399\AppData\Local\Temp\FavGCalSchedulerClone-acceptance-914cbff4e1c7405f8c1bb68efff9c428`。タイトルに「受入試験」、画面の未同期件数0を確認。
- Computer Useからのwindow activationは2回失敗し、許容された1回の状態再取得でも入力不可のため、誤操作防止で操作停止。画面表示後の予定編集/検索/表示切替/保存・取消、SCD起動は未実施。既存Phase 10Fの過去UI確認を今回の検証結果に重複計上しない。
- 通常アプリ、実データ、設定、OAuth情報は操作なし。Google OAuth/APIも未接続。合成受入root以外にデータを作成していない。
- 最終状態: 自動検証は通過、GUI試験は部分状態。ChatGPTによる最終レビュー待ちで停止。実運用への移行なし。
## Phase 10I — 最終受入・手動確認への引継ぎ (2026-12-08)

### CR-02補足確認と修正

- 開始基準 `renewal/develop` @ `49ef049ceff18fb0397c82efbacdda050d4d68d4`。指示 `renewal/instructions` @ `6c0855bc8a03e9b87ae38f7f13e259ac87feb132` (参照のみ)。
- 製品/回帰コードcommit `4d2d653` (`fix: restore synced recurrence exceptions on undo [skip ci]`)。以下のRelease build/FDD/SCDはこの製品コードから生成。
- Phase 10G/HのCR-02回帰は同期前Undoが中心で、個別発生の別calendar移動→同期→Undo→再同期は未検証だったため、synthetic `CalendarMoveApi` の2ケースを追加 (生成occurrence / Google IDを持つsaved exception)。
- Red再現: saved exceptionは初回同期でsource masterへEXDATEを保存し、元exception IDをconditional delete、destinationへstandaloneを作成できた。Undo後の再同期では削除済み旧IDへのGETが404相当となり、同期1件失敗した。API操作記録は `get:A:remote-single-exception:False`。生成occurrenceは同シナリオで成功。
- 根本原因: Undoは確定削除済みsource exceptionを復元したが、AtomicWriterの既定動作が同一local IDに残る旧Google ID/ETagを自動継承したため、復元exceptionがstale remote IDを保持した。
- 修正: `CalendarRepositoryAtomicWriter.SaveEventsAsync` に今回の保存イベント内に限る `clearRemoteLinkIds` を追加し、重複/空/保存対象外IDを拒否。同一SQLite transactionで指定IDの既存remote link継承だけを抑止する。Undoはsource exceptionの削除同期が確定済みの場合に限って旧ID/ETagを外す。同期後は復元masterからsynthetic occurrence IDを解決し、条件付き更新する。その他の通常保存のremote link保護は維持。
- 緑検証: `SingleOccurrenceCalendarMove_SyncUndoResync_RestoresOnlySourceOccurrence` 2/2 pass。source EXDATE/exception tombstone、destination standaloneの内容・日時・件数、Undo時のdestination削除、EXDATE除去、復元exceptionのoriginal/start/end/contentとrecurrence expansion一致を確認。fakeはmasterのRRULEを展開して、新しいremote occurrence IDを生成するモデル。Google API実装そのものの404/再作成動作を模倣したとは扱わない。
- TRX: `%USERPROFILE%\.codex\toolchains\phase10i-results\phase10i-cr02-final-assertions.trx`。旧IDへGETしないこと、旧deleted IDをAPIに復活させないことを検証。

### 検証・レビュー

- Windows App Release full suite: 1049 passed / 0 failed / 0 skipped (`phase10i-app-release.trx`)。このrunは製品修正を含むRelease App DLLで実施。後から追加した最終日時比較assertionsは上記targeted 2/2で別途実行。
- Release solution build: `dotnet build FavGCalSchedulerClone.sln -c Release --no-restore -m:1 --nologo` 成功、0 error、NU1510警告1件。
- Core Debug/Release 555/555各件はCore変更なしのためPhase 10G/H既存証跡を再利用。GUI/実Google/OAuth検証とは独立。
- 独立reviewer `phase10i_cr02_review` (GPT-6 Luna Low) がAtomicWriter clear-link input validation、Undo経路、fake回帰条件をreview。Critical/High/Medium/Low指摘なし。追加の開始/終了日時assertionsも別途reviewされ、指摘なし。reviewerはテスト・build・外部API操作をしていない。
- Superpowers: systematic-debugging、TDD、requesting-code-review、verification-before-completionを適用。Redは旧IDへのGET/同期失敗、Greenは修正後pass。

### 最終配布候補

- FDD: `%USERPROFILE%\.codex\toolchains\phase10i-artifacts\fdd\FavGCalSchedulerClone.App.exe`; deployment `framework-dependent; requires .NET 10 Windows Desktop Runtime x64`; manifest files 65、checksum records 66、不一致0、unknown NuGet licenses 0、アプリLICENSE未宣言。
- SCD: `%USERPROFILE%\.codex\toolchains\phase10i-artifacts\scd\FavGCalSchedulerClone.App.exe`; self-contained、manifest files 522、checksum records 523、不一致0、unknown NuGet licenses 0、アプリLICENSE未宣言。
- 両exe SHA256 `cb817cfd750efc44f3f09941f4eec77abae2cf4ae9c10f436c56dcd929223e1f`。payloadは全件SHA256SUMSと照合済み。実配布・署名・公開なし。
- 旧Phase 10G成果物は再利用せず、製品変更後のものをPhase10I隔離出力先に生成。FDD/SCDを起動したGUI検証は今回未実施。

### GUI手動確認への引継ぎ

- 前回の専用受入FDD process PID 23032は未操作。acceptance instance IDごとにmutex/IPC namespaceが分離されることをApp実装で確認。以下のそれぞれに新しいGUIDを生成し、FDDとSCDで別々の一時rootを使う。既存アプリや通常AppDataへのfallbackを避けるためrootを再利用しない。
- FDD起動 PowerShell:

```powershell
$acceptanceId = [guid]::NewGuid().ToString('N')
$acceptanceRoot = Join-Path $env:TEMP "FavGCalSchedulerClone-acceptance-$acceptanceId"
& 'C:\Users\e1399\.codex\toolchains\phase10i-artifacts\fdd\FavGCalSchedulerClone.App.exe' `
  "--acceptance-root=$acceptanceRoot" "--acceptance-id=$acceptanceId"
```

- SCD起動 PowerShell (FDDと別の新規GUID/rootで実行):

```powershell
$acceptanceId = [guid]::NewGuid().ToString('N')
$acceptanceRoot = Join-Path $env:TEMP "FavGCalSchedulerClone-acceptance-$acceptanceId"
& 'C:\Users\e1399\.codex\toolchains\phase10i-artifacts\scd\FavGCalSchedulerClone.App.exe' `
  "--acceptance-root=$acceptanceRoot" "--acceptance-id=$acceptanceId"
```

- 画面タイトルが`FavGCalSchedulerClone (受入試験)`であることを確認後、通常のウィンドウ幅で月/週/日・前後移動・上部操作1段・検索、予定編集の開始/終了時間左とアラーム右を確認。合成予定/ToDoの作成・編集・検索・calendar移動・Undo・削除、繰り返し1発生回のcalendar移動/Undo、通知/スヌーズ、tray/終了を操作。合成CSV/ICSだけでimport/export。FDDとSCDを個別に初回起動/正常終了確認。
- sync、Google Calendar接続、OAuth認証、client JSON指定、実ファイルのimportは行わない。同期後Undoの実API動作はsynthetic回帰だけで確認し、実Google意味論は別承認事項。実施したGUI項目はユーザー自身が`docs/renewal/WINDOWS_ACCEPTANCE.md`の表へ状態/証拠を記録する。
- GUI全体は未完了。今回Computer Use再試行なし。ChatGPTの最終レビュー待ち、実運用移行なし。
