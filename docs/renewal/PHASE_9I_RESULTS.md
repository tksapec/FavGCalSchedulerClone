# Phase 9I — データ保全・同期信頼性の完了記録

実施対象は `renewal/develop`、開始SHA `ea1c4834260e0bbf94bf98ce3f372c1f5e413c33`。指示書 `COMMON.md` と `PHASE-9I-DATA-SAFETY-AND-SYNC-RELIABILITY.md` は `renewal/instructions` の指定SHA `0e1fe577f17110950e5a16cf7720d05ee0433a31`から参照し、mergeしていない。main、候補branch、指示書branchは変更していない。Google Calendar実アカウント、OAuth情報、ユーザーDBは使用せず、GitHub Actionsも起動していない。

## I9-01〜07

| Slice | 調査・原因/判断 | 修正・回帰検証 | commit |
|---|---|---|---|
| I9-01 取込承認 | FavGCal取込の解析結果と後段の設定/Pull副作用順を追跡。未解析・変更後snapshot・別解析の遅延完了を承認UIで区別する必要を確認。 | UIは承認済み解析結果を表示し同じsource snapshotの取込を要求。import由来の設定/Pullより前に入力確認。Core gate 4/4、Release Windows solution cross-build 0 warning/error。Windows caller runtimeは未実施。 | `2638c0ddc2dcc42a9a4e70a31b6c09ec4abfc536` |
| I9-02 snapshot/parser | header discovery、hash、parseで別々にファイルを読み、headerと実データが異なる版になり得る点、解析結果の可変イベント再利用を確認。 | header/records/hashを同一snapshotへ結び、解析をone-use化、importへ所有権分離したevent cloneを渡す。snapshot置換・事前cancel等のCore 12 tests成功。Windows UI regressionはcompileのみ。根拠のない全体file size上限は追加せず、ReadAllBytes/parsed eventsのメモリ比例は残存リスク。 | `975e6e2e9eda66ae375bce718de7ffdec153bcfe` |
| I9-03 OAuth binding | token keyは従来どおり固定。client secret JSONの同一path差替えではclient_idが変わっても既存primary calendar bindingだけでは区別できない。 | 公開client_idを既存bindingへ記録し、旧binding/同一pathでの差替えは確認を要求。sync前にclient IDとprimary calendarの両方を検証。合成client/token/APIで変更client・別primaryをwrite前に拒否。Core binding tests成功、Windows ViewModel runtime/実OAuthは未実施。方式、scope、token path、DPAPI CurrentUser、token内容は変更なし。 | `bb26ae6d9ec62107caba3829832bc9f8e9f4c30d` |
| I9-04 cross-instance restore | repositoryのmarker checkとSQLite openの間に別Repository/processが介入できる競合をprocess/barrier fixtureで再現。 | DB path単位のmutex、connection lease、restore-exclusive intentを追加。native poolingを無効化しhandleとleaseの寿命を一致させた。restore targeted Release 9/9、coordination+crash Debug 7/7、swap中の新規open遮断とstale process lease回復を確認。Windows固有sharing/ACL、電源断、coordinationを迂回する外部SQLite clientは未検証/非制御。 | `6ae6e3b51e212bf9afab5c115f19eae033e8f3f2` |
| I9-05 search CTS | cancel/disposeと並行token参照で`ObjectDisposedException`になる再現を確認。 | `CancellationToken`をRequest構築時に固定し、released/current generation検査を同期。CTS lifetime tests 6/6。Windows UI dispatcher/bindingはruntime未実施。 | `514b91a280d83a6493e07750b2735ad49ed5ddb0` |
| I9-06 sync failure | Google SDK pinned versionのHTTP retryをfake handlerで確認。要求済みcancelの`TaskCanceledException`がtransport timeoutと誤分類される条件を再現。 | requested cancellationをtimeoutより先に分類。readはCancelled、writeは適用有無不明として保留し再送しない。classifier 23/23、adapter HTTP 16/16。503のみ安定ID/marker/bodyで最大3回。429/403/500/timeout/cancelは1回。Retry-Afterは公開されないため表示・挙動を主張しない。 | `6d29c09d58a012c227bba3fc633f06d6afce8cd7` |
| I9-07 reminder privacy | notifier例外、音声path、metadataがDB履歴/attempt/diagnostics/Debugへ入る呼出経路を追跡。ローカル通知履歴はtitle/calendar contextを表示する必要があり、reminder diagnostics独自の共有export経路は見つからない。 | 例外型/SQLite code allowlist、sound/toast status allowlistを導入。新規永続化・Debugに生例外、予定本文、token、email、絶対path、CRLFを含めない。legacy free-form errorは読込表示時にmaskし、レコード・イベント文脈・DB値は一括削除/移行しない。合成sentinelとlegacy SQLite tests追加。 | `36862fef4f9a786e6ab86b03ccad1e39ff97dc83` |

## 最終品質ゲート

- Cloud Core.Tests: **500 passed / 0 failed / 0 skipped**。開始時Phase 9H基準479から+21。全体のcase数は全slice累計であり、Phase 9I個別のtarget suite結果は表に記載。
- `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`: Windows向けRelease solution cross-build成功、0 warning / 0 error。Windows test assembly compileを含むが、WPF/Windows runtime testsを成功扱いしていない。
- `git diff --check`: Phase 9Iの実装sliceと最終文書差分で確認。
- restore fault/crash testsはI9-04のDebug/Release targeted runsで確認。配布script変更なしのためPowerShell/FDD/SCDを再実行していない。
- audit ledger: 既存基準386行から現行tracked filesへ再照合。重複0、partial/uninspected 0、監査対象漏れ0へ更新。Phase 9Iで触れたファイルは差分と影響範囲を再確認し、過去の全ソース監査を繰り返していない。
- 通知ユーザーデータのローカル保存、OS profile ACL/DPAPI、実WPF音声、Windows file-lock/ACL、実OAuth/CalendarはCloudで未検証。Windows受入手順は `WINDOWS_ACCEPTANCE.md` を参照。

## 監査・意思決定

変更差分は各個別commit後に確認した。I9-07独立レビューではformatterがApp型を参照するとの指摘があったが、`IReminderNotifier.cs` はApplication projectへCompile Linkされており循環参照ではないことをcsprojとRelease buildで確認した。Phase 9I全体の独立レビューでは次の境界が指摘された。

- **Ruling — validation後の同期中に入力ファイルが変化する競合窓**: preflightのhash/file-set validationはGoogle Pullへ入る前に完了する。ユーザーが明示した既存予定照合Pullの実行中に外部ファイルが変われば、その後の保存直前検証でimportは中止される一方、Pullによる既存Google予定のローカル同期は既に完了している可能性がある。このPullはデータ移行とは独立した明示選択の同期処理で、同期を戻す安全なrollbackはできない。現在のcatchは`GoogleCalendarVerificationCompleted`を設定し、MainWindowは「照合済みで既存予定が更新された可能性がある」と通知する。指示の「前段validation＋後段検出＋後段変更時の副作用通知」に沿うため、無理に同期engineとimport transactionを統合せず、この挙動を保つ。誤判断時のコストは、importが中止されてもPullの既存予定/同期tokenがローカルDBに反映されること。実装箇所は`MainViewModel.ImportExport.cs`、`FavGCalSchedulerImportService.cs`、`MainWindow.xaml.cs`。
- **未判定の設定sidecar**: `schedule.ini`はcalendar file path setを再解決して比較し、importは利用者が承認した`FavGCalImportAnalysis`の順序/解析payloadを使用する。optional `FavGCalScheduler.ini`設定取込は`ImportSettings`選択時の別副作用で、calendar event previewには設定値を表示しない。最終レビューでは具体的な不正動作を再現していないため新規欠陥とは断定せず、設定sidecar自体をimmutable event snapshotの一部とする変更もしなかった。

上記以外に、I9-04 lock/lease、I9-05 CTS、I9-03 identity binding、I9-06 cancellation/retry、I9-07 privacyについて具体的な問題指摘なし。レビュー担当はruntime/WPF/実外部連携を再実行していない。Superpowersのusing-superpowers、systematic-debugging、test-driven-development、executing-plans、verification-before-completion、requesting-code-reviewを使用。指摘を指示書の境界に照らして評価し、コード修正は不要と判断した。

Phase 9IはCloudで許可された7 sliceとCore/クロスビルドゲートを完了。静的差分レビュー100%はWindows実機検証・全体独立レビュー完了を意味しない。local Codexへ移行せず、ここで停止してChatGPT再レビュー待ちとする。
