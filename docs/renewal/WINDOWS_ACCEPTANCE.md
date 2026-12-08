# Windows実機受入手順

## Phase 10I — 最終候補GUI受入を利用者へ引継ぎ (2026-12-08)

- Phase10Iコードcommit `4d2d653`。補足合成テストでsaved recurrence exceptionの別calendar移動→sync→Undo→resyncを修正後2/2確認。App Release full 1049/1049、Release solution build成功。詳細は [PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md](PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md)。
- FDD: `%USERPROFILE%\.codex\toolchains\phase10i-artifacts\fdd\FavGCalSchedulerClone.App.exe` (外部.NET 10 Windows Desktop Runtimeが必要)。SCD: `%USERPROFILE%\.codex\toolchains\phase10i-artifacts\scd\FavGCalSchedulerClone.App.exe`。
- 各起動ごとに新しいGUIDを作り、`%TEMP%\FavGCalSchedulerClone-acceptance-<GUID>`と同じ値の`--acceptance-id`を渡す。Phase10I結果書のPowerShell例を使用。FDD/SCD/再起動のrootを使い回さない。通常版・AppDataへのfallbackを避ける。
- ウィンドウタイトルに`(受入試験)`があることを確認。一般予定/ToDo操作、検索、移動/Undo、recurrence個別回移動、通知/tray、合成CSV/ICS、FDD/SCD起動終了を確認。実OAuth/Google接続・client JSON・実データimport・同期はしない。未実施項目は未完了のまま記録。
- 手動確認項目:
  1. FDD初回起動、タイトル、空の合成root、月/週/日・前後移動と上部操作が1段のまま操作できること。
  2. 予定編集で開始/終了時刻が左、アラームが右に表示され、保存/キャンセルが機能すること。
  3. 合成予定/ToDoを作成・編集・検索し、異なる合成カレンダーへの移動、Undo、再移動を確認。削除は自分で作成した合成項目だけに限る。
  4. 合成繰り返し予定の個別発生を別calendarへ移動し、source occurrenceの抑止とdestination表示、Undo後の復元を確認。実同期はしない。
  5. 通知とsnooze、trayへの最小化、trayからの復帰、終了を確認。
  6. 個人情報を含まない合成CSV/ICSのみでpreview/import/exportを確認。
  7. 別の新規GUID/rootでSCDも初回起動し、画面を確認して終了。2つのexeの起動ファイル名/表示が正しいこと。
- Phase全体のGUI受入は利用者の操作完了まで未完了。実運用への移行なし。

## Phase 10G–10H — CR-01～06修正・安定性終結 (2026-12-08)

- Windows App Debug/Release各1047/1047、Core Debug/Release各555/555成功。FDD/SCD隔離生成・payload checksum/manifest照合成功。独立reviewでHigh/Mediumなし。
- 受入モードFDD起動画面を確認したが、Computer Useのウィンドウアクティブ化が失敗し、GUI入力試験とSCD起動試験は未完了。実OAuth/API接続なし。
- CR別の原因、回帰試験、成果物SHA256、制約、未完了GUI項目は [PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md](PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md)。

## Phase 10E — 最終GUI受入 (2026-12-06)

- FDD受入mode起動、初期化、合成予定作成/編集/検索、合成ToDo作成/完了、月/週/日view切替を確認。通常プロセスに触れず、TEMP直下の新規ID結合rootのみ使用。実OAuth/API、通常DB/token未使用。
- GUI全体は**未完了**。画面点灯後にToDo作成/完了、予定編集、1件の検索結果を確認したが、複製/移動/Undo、recurrence UI、通知/tray、import/export、restart、SCD起動等は未実施。通常版の停止やOS設定変更もなし。
- Phase 10Eコード修正後App Windows Debug/Release suite各1038/1038 pass、Release build成功 (NU1510 1 warning)。FDD/SCD再生成・manifest/checksum全件照合。結果、GUI証跡、制約は `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md` を参照。最終受入はChatGPTレビュー待ち.


## Phase 10D — targeted recurrence move and cleanup revalidation (2026-12-06)

- Local Windows x64 / .NET SDK 10.0.404, same worktree/account, base `fb5115949897d6623a7b41f52a270b4363cba061`.
- Final Windows Debug/Release suites: 1037/1037 each; Core Debug/Release: 555/555 each; 0 failed/0 skipped. One Release-suite cleanup race in `SearchEventListTests` was reproduced and fixed by draining each synthetic `MainViewModel` before deleting its lease directory; targeted Release tests 11/11 and final full suite pass.
- Release solution build succeeded (1 existing NU1510 ProtectedData warning, 0 errors). Windows FDD/SCD republished into `C:\Users\e1399\.codex\toolchains\phase10d-artifacts\fdd` and `...\scd`; manifest and SHA256SUMS verified for all payload files (FDD 65/66, SCD 522/523), unknown NuGet license 0. Application LICENSE is not declared. No executable launched.
- See [PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md](PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md) for recurrence expansion / exception move and Undo matrix, independent review scope, exact test/artifact paths, GUI handoff command, and remaining GUI/OAuth tasks. GUI/Computer Use/real OAuth/API remain unperformed and Phase 10 remains pending ChatGPT final review.

## Phase 10C 実績と残項目 (2026-12-06)

- 同一Windowsアカウント上でSDK 10.0.404を専用toolchainsから使用。テストは合成temp root/fixtureを使用し、通常AppData・既存アプリprocess・設定・OAuthを操作していない。
- Windows-targeted全自動testsの最終結果はPhase 10C結果書に記録。GUI操作、実OAuth/Google接続、配布exe起動はPhase 10Cの指示で対象外。これらをWindows GUI受入完了として扱わない。
- 安全境界テスト、HTTP/API拒否fake、合成DBのWindows runtime testsと実画面操作は区別する。実運用移行・既存データ移行はChatGPT最終レビュー後の別判断。
- SDK 10.0.404でWindows Debug/Release suite各1032件、Core Debug/Release各555件が全件成功。FDD/SCDのmanifest/checksum検査も成功。GUI、実OAuth/API、FDD/SCD起動は未実施であり、Windows画面受入は未完了。

Cloudの合成テスト・クロスビルドとWindows実機で確認する操作を分けて記録する。ここに記載する受入れは実施済みを意味しない。実Google Calendar/API、OAuth client secret、ユーザーDBは明示的な別承認がない限り使用しない。

## 実施前提

- 最新の `renewal/develop` を取得し、Windows PowerShellで `dotnet --info`、`dotnet restore FavGCalSchedulerClone.sln`、`dotnet build FavGCalSchedulerClone.sln --configuration Release` が成功したコミットを使う。実施結果にはそのSHAを記録する。`scripts/cloud-env.sh` はLinux Cloud用であり、Windows手順の要件ではない。
- 専用のWindowsテスト端末または破棄可能なVM、合成SQLite DB、架空カレンダー/API fixtureを用意する。DPAPI、通知音、トレイ、IPCは実Windowsで別々に確認する。
- 破棄可能なWindows user profile/VMを使い、既存ユーザーのAppData、実database、token directoryをアプリへ接続しない。既存database/tokenをtest directoryへコピーして流用しない。app data rootをfixture前に確認し、合成DBと合成OAuth/client fixture以外がないことを確認する。
- `client_secret.json` とOAuth tokenは実資格情報を受入れ成果物やログへコピーしない。認証方式の試験は合成fixtureまたは別途承認されたテストアカウントに限定する。
- 失敗時はアプリ版、Windows版、DPI設定、操作手順、時刻/zone、エラーコード、合成DBの複製を記録する。予定本文、token、OAuth JSON、DBを共有しない。

## 表示・アクセシビリティ

| 操作 | 前提/手順 | 期待結果 | 失敗時の安全な停止と証拠 |
|---|---|---|---|
| ウィンドウ幅 | 960 / 1180 / 1600 DIP相当で起動し、横幅を連続変更する | メニュー・カレンダー・詳細paneが重ならず、横スクロール依存にならない | 描画崩れのスクリーンショットとDPI値のみ保存 |
| DPI/複数モニター | 100/150/200%を設定し、異なるDPIのmonitor間を移動 | 文字、月グリッド、popup/dialogが画面外へ消えず再配置される | 表示問題を記録し、ダイアログ保存を行わず終了 |
| 月表示のキーボード/UIA | 月表示で予定にTab/矢印、Enter/Spaceを操作し、UIA treeとNarrator/NVDAで読む | 日付・予定名・選択状態が一貫し、同じ予定peerが重複segment間で同一要素として扱われる | UIA tree、キー順、支援技術名/版を記録。予定編集はキャンセル |
| QuickSearchページ | 合成データ201件以上を検索し、前/次/最終ページと検索更新を操作 | 件数、ページ範囲、button enabled状態が更新され、古い結果へ移動しない | query本文を記録せず件数と状態遷移を記録 |
| 繰り返し予定の部分表示 | 10,000-work上限を超える合成系列で月表示を開き、その後予定編集、同期状態更新、月移動を行い、完全な系列へ切り替える | 省略中の注意がoperation statusに隠されず、予定編集・通知・検索の結果へ部分表示上限が誤適用されない。完全snapshotで注意が消える | fixtureの件数/系列条件と表示状態のみ記録。Google同期は実行しない |
| IME/high contrast | 日本語IMEで検索・件名を入力し、Windows high contrastを切替 | composition中に検索が誤確定せず、focus/selection/errorが視認可能 | 入力内容を記録せず再現キーとUI状態を記録 |

## 時刻・夏時間

| 操作 | 前提/手順 | 期待結果 | 失敗時の安全な停止と証拠 |
|---|---|---|---|
| DST重複時刻 | `America/Los_Angeles`相当のzoneで2026-11-01 01:30を新規予定の開始/終了へ設定し、各「1回目/2回目」を別々に選んで保存後再読込 | 各候補のUTC offset/instantが選択どおり保存され、再読込でも保持される | DBは合成データだけを使い、offset/instant・zoneだけ記録。同期しない |
| DST候補未選択 | 重複する01:30を入力し候補未選択のまま保存 | 保存を拒否し、選択欄にfocusと説明を表示する | 保存されないことを確認してダイアログを閉じる |
| DST欠落時刻 | 2026-03-08 02:30を入力 | 不正な時刻として保存を拒否し、前後の有効時刻を案内する | DBに不正値が保存されていないことを合成DBで確認 |
| 既存時刻 | 既存eventを読み込み、編集せず保存。次に重複時刻の別候補へ明示変更 | 無変更では元instantを保持し、明示変更時のみ選択instantへ更新する | 不一致なら保存せず合成DBを破棄 |

## 起動、通知、同期、復元、配布

| 操作 | 前提/手順 | 期待結果 | 失敗時の安全な停止と証拠 |
|---|---|---|---|
| 二重起動/IPC | 1つ目を最小化またはトレイへ移動し、別プロセスから2つ目を起動 | DB初期化や同期を二重実行せず既存windowを表示/復元する | process IDと結果のみ記録、DBをコピーして保管 |
| 終了/通知 drain | 通知送信中・同期tick中に通常終了。次にキャンセル/timeout経路を試す | 待機/強制終了選択が提示され、通常終了ではowned task完了後に閉じる | 強制終了時は合成DBを隔離して再利用しない |
| アプリ内popup/音 | 合成予定通知を許可/拒否/スヌーズし、音設定を各1回試す | 状態がUI/履歴へ反映し、スヌーズ保存失敗なら配信を確定表示しない | popup本文はfixtureのみ。通知状態DBを複製し、tokenは含めない |
| 同期保留/競合 | synthetic HTTP/API contractを使い、Windows画面から保留・競合previewを表示して選択操作する | Cloudで確認済みのSDK error分類/再送試験とUI操作を区別する。確認済みpreview対象だけ承認し、新規競合・曖昧POST・重複mappingは保留 | 実APIへ切替えず、診断CSVから本文/token/生例外が除去されることを確認 |
| backup restore | 合成backupを復元し、各swap/rollback fault markerと再起動を試験 | 失敗時markerを保持し、別プロセス起動が新規DB作成や同期を行わない | marker/旧DB世代を削除せず、手動復旧判断前に再起動を止める |
| CSV/ICS | 空、境界、重複、巨大行/添付、改行、無効日時の合成ファイルをpreview/import/export | previewで件数・不正行を示し、明示承認なしに一部取込しない | 実ユーザーファイルを使わず、失敗artifactをアクセス制限した作業dirに留める |
| FDD/SCD | 隔離Windows VMで未署名のテスト成果物を初回起動する | FDDはapphost文書を含み.NET/Windows Desktop runtimeを外部要件として表示する。framework runtime pack文書は含めない。SCDは.NET Core runtime/Windows Desktop runtime/apphostの実際のpack版とlicense/notice文書をmanifestどおり含む。NuGet package copyrightはmanifestと各原文nuspecを確認する。アプリ自身のLICENSEは未宣言であり、権利者判断なしに公開・配布しない | 成果物は公開せず、合成profile/DBで実行する。既存AppData/database/tokenを開かない。SHAと不足文書名だけ記録 |

## 受入れ結果の記録

各行へ `未実施 / 合格 / 不合格 / 環境制約`、実施者、コミットSHA、OS/アーキテクチャ、表示スケール、再現手順、証拠パスを記録する。未実施やCloud合成成功をWindows合格へ読み替えない。Windows実機のデータ保護試験では、失敗時に同期・起動を続けず、破損または世代不明のDBを隔離して停止する。

## Phase 9I追加項目（Cloud synthetic results are not Windows acceptance）

| 項目 | Cloudでの確認 | Windows実機状態 / 残確認 |
|---|---|---|
| FavGCal import consent/snapshot | confirmed snapshotと副作用順のCore gate 4件、解析snapshot/parser testsを実行。Windows caller testsはRelease compile済み。 | 未実施: 未解析/解析中、A→B source切替、同path内容変更、キャンセル時に設定/Pullが無変更であることをWPF操作で確認。|
| OAuth client binding | 合成client JSON/token/APIでclient_idとprimary calendar不一致をwrite前に遮断。既存client_secret方式は維持。 | 未実施: 合成credential fixture下で設定変更/取消prompt、profileのDPAPI CurrentUser token保管を実機確認。実ユーザーOAuthは禁止。|
| Cross-process restore gate | Linux process lease kill/recovery、restore中のnew repository open阻止、fresh repository reopenをsynthetic testで確認。 | 未実施: Windows named mutex/file sharing/ACL、別process、アプリ再起動とrestore journal/fail-closed recoveryを確認。電源断は別試験。|
| Search request CTS | Core coordinator test 6件成功。token read/dispose/current-generation raceを決定的fixtureで確認。 | 未実施: WPF search dialogでquery/page/view切替とclose中のdispatcher binding/stale-result抑止を確認。|
| Sync cancellation vs timeout | fake SDK HTTP tests 16件、classifier tests 23件。requested cancellationとtimeout、POST retry上限/安定IDを確認。 | 未実施: UIからキャンセルしたときread/write表示、未知write outcome保留、再起動後の復旧導線を確認。実APIへ接続しない。|
| Reminder diagnostic privacy | synthetic notifier例外にtitle/body/token/path/email/CRLF sentinelを混ぜ、production SQLite fieldsとlegacy read maskを確認。Core suite合格。 | 未実施: 実Windows profile ACL/DPAPI、WPF notification/sound、通知センターで安全な固定エラーとローカル予定context表示を確認。|

以上は受入手順であり、実施結果はすべて未実施。Phase 9I Cloud合成試験やcross-buildをWindows実機合格へ読み替えない。


## Phase 9H追加項目（Cloud compile/testとWindows runtimeを分離）

| 項目 | Cloudで確認したこと | Windows実機状態 / 残確認 |
|---|---|---|
| FavSchedule破損record取込 | 共通production parserのCore合成テスト5件成功。App importer test compile済み | 未実施: 実WPF preview/importで破損件数と警告表示、file-change安全停止を確認 |
| post-commit import refresh失敗 | Coreのatomic SQLite save後fault injection 2 case成功。WPF caller test compile済み | 未実施: CSV/legacy UIが「保存済み・表示更新失敗」と示し、再取込を促さないこと |
| Quick Search query変更 | 201件超のA→B page invalidation regressionを追加しWindows-target compile済み | 未実施: 検索欄/page controls/selectionの実UI stateを操作確認 |
| Startup/shutdown source contract | stale token/order assertionsを現行実装に整合、Release cross-build成功 | 未実施: startup中終了、owned-task drain、IPC/UI lifetimeのWindows runtime確認。構造testを動作試験とみなさない |
| Restore crash configuration | 同一test assembly child probeをDebug/Release各5件、Linuxで成功 | Windows OS固有のpower loss/ACLは未実施。Linux process-kill試験と同等扱いしない |

## Phase 9K追加受入れ結果（Cloud検証と分離）

コードSHA `0ab15deabcfb641bf8aefff590fca508a1203bb2` のCore合成試験とWindows-target cross-buildは成功したが、以下のWindows実機項目は**未実施**。Cloud成功を実機合格に読み替えない。

| 項目 | Cloud結果 | Windows実機状態 |
|---|---|---|
| snooze期限後の再送 | synthetic SQLiteで単一/ToDo/複数候補、欠落・破損期限を含むCore test | 未実施: 合成profileでスヌーズ保存後、再起動・期限前/後・保存失敗をUI/通知で確認 |
| recurrence split | production helper/expander合成harness成功。RRULE/RDATE/DATE/TZID fail-closedを確認 | 未実施: WPFでsplit scope確認、編集後表示/通知/同期を確認。Google接続は禁止 |
| 月表示drag/keyboard/UIA | Release Windows test assembly compile。drag state source tests | 未実施: capture後pointer hit area外drag、keyboard focus、UI Automation peerを確認 |
| Dialog error privacy | guard経路のsource regression test | 未実施: 合成 sentinel exceptionを設定/同期/診断画面へ投入。直接catchを通るpathでは再現データを外部共有しない |
| restore child process | Linux Debug/Release各4件成功 | 未実施: Windows file share/mutex/ACLと再起動後fail-closedを合成DBで確認。power loss保証は別途 |
| runtime/deployment | FDD/SCD manifest/hash/license文書をCloud検証 | 未実施: 合成profileのWindows隔離VMで起動。アプリLICENSE未宣言のため公開/配布しない |

Phase 9Lの非自己参照パスに対する独立レビューとI-043対応は完了。ここに列挙したWindows実機受入は未実施であり、Cloudクロスビルドやテスト成功と区別する。Windows受入の着手はChatGPT最終レビューとユーザー承認を待つ。


## Phase 10 実施状態 (2026-12-06)

指定基準SHA `9eae42041e8a9b5d90973c7c583a72ca457f1ff2` でWindows作業worktreeを準備した。Windows 10.0.26300 x64 / PowerShell 7.7.0。Phase 10初回時点ではSDK 10.0.404未導入。Phase 10Aで専用toolchains内へ検証済みSDKを展開し、Windows Release restore/buildとFDD/SCD生成・metadata検証が成功。現在profileから分離されたVM/test accountは確認できず、アプリ起動、solution test、DPAPI/ACL、GUI試験は未実施。Phase 10は未完了であり、詳細と再開時の必要操作は [PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md](PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md) を参照。


## Phase 10A再開状態 (2026-12-06)

SDK 10.0.404を公式hash照合後の専用toolchainsへ展開し、Windows Release restore/buildを実行。W4のFDD/SCD生成、manifest/checksum/license確認も成功。FDD/SCDのapp起動は未実施。専用profileが未確認で、通常profileと同じAppDataに解決されること、同名アプリprocess稼働中を検出したため触れていない。Windows full tests、W2/W3 GUI/DPAPI/ACLも未実施。I-060のrelease tooling修正は独立review passし、`cad4aef4b42df511cf912a9d8bad0991f5df102d`へPush済み。受入全体は未完了。必要操作と詳細証拠は [PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md](PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md) を参照。
