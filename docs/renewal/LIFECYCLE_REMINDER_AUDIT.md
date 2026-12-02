# 通知・常駐・起動終了監査

対象: main `ec1ebc34f290ef42844c4c852f7da2057bd3255a` のコード。2026-12-01にstatic review。Windows実機・強制終了試験は未実施。

## 起動と停止の状態遷移

```text
起動 → Local mutex取得
  ├─ 取得失敗: MessageBox → 2つ目のプロセスを終了
  └─ 成功: DI生成 → 祝日データ読込 → tray icon生成 → MainWindow表示
       → ViewModel/DB初期化 → reminder即時確認 → 30秒timer開始
       → 自動同期timer開始 → Operational Status refresh
閉じる: 1回目は通知を表示してwindowを隠す
tray終了: MainWindow.Close → Reminder Stop/Dispose → App.OnExit → 表示月保存 → DI破棄 → mutex解放
```

`App.xaml.cs:28-57, 132-176`ではwindowを先に表示し、startup initializationをfire-and-forgetで開始する。DB初期化例外はloggerとMessageBoxに渡る。`ApplicationStartupService.cs:109-126`のfinallyでmaintenance/restart中でなければwindowを再有効化するが、初期化失敗後の再試行UI/サービス再構築経路は見つからなかった。通知monitorだけが失敗した場合はMessageBox後に自動同期timerの開始へ進む。

多重起動は`Local\\FavGCalSchedulerClone.SingleInstance`で拒否する。二次起動は`App.xaml.cs:30-35`でMessageBoxを表示して終了するため、稼働中のwindowを前面化しない（I-022）。トレイ内の「表示」は`ShowMainWindow()`へ接続される。1回目の閉じる操作は`MainWindow.xaml.cs:401-414`でキャンセルされ、ユーザー通知後にHideする。トレイ終了中にDB maintenanceなら`App.xaml.cs:222-245`が終了を拒否する。Windows session endingの個別処理/ユーザー確認は見つからず、OS終了実測は未確認。

`App.OnExit`は`DisplayMonth`のみflushする。reminder停止のdiagnostic保存はfire-and-forget、通知Timerのcallbackと自動同期Timer Tickも稼働中処理をdrainするlifecycle APIなし。DI破棄時にtimer/DI singletonをdisposeするが、active callbackの終了をawaitしない（I-023）。データ破損やlossを確認したものではなく、競合窓を潜在リスクとする。

## Reminderの時刻・対象・永続状態

- `ReminderNotificationService.cs:46-85`の`StartAsync`は初回に即時checkし、30秒間隔Timerを開始。Timer callbackはtaskをfire-and-forgetするが、SemaphoreSlim gateがcheckの重複実行を直列化する。保守処理はtimerを止め、gate取得後に診断を書き、resume時に再checkする。
- 判定期間は現在時刻の1日前から30日後。一般予定は通知設定と発生日時から候補化。開始時刻を過ぎた通常予定は通知対象外。ただし0分通知は二回分のpoll intervalのgraceを持つ。終日予定はローカル9時を基準にする。ToDoは期限日08:15 localに1回、完了済/期限日終了後は通知しない。休日やスリープの特別な補正はない。
- 起動時・スリープ後には現在時刻で再評価する。予定開始前に復帰すれば期限を過ぎた通知候補を拾えるが、通常予定の開始後は`IsPastForReminder`で除外される。ToDoは期限日中の復帰なら遅延通知され、日付終了後は通知されない。Windows時刻/zone変更、DST gap/overlap、長期停止後のUI動作は未実機確認。
- 発火、snooze、履歴、診断、最終エラーはRepositoryのsetting key JSONに保存。発火履歴は60日、履歴は50件で制限。配信失敗は同一発生キーを5分窓で集約する。破損JSONは空状態として読み込み、エラーをDebug出力する。履歴保存失敗時にも先に`reminder:fired`を永続化するため、既存`ReminderDeliveryDurabilityRegressionTests`はhistory failure後の重複を防ぐ。
- 通知成功→`SaveFiredStateAsync`の間で終了/DB書込み失敗すると再通知される余地がある。永続化とWindows popup表示を原子的にできないため、厳密なexactly-once配送を保証できない（I-024）。failed state writeを起こすテストは現状見つからなかった。
- `PauseForMaintenanceAsync`はin-flight checkをgateでdrainする一方、通常終了時の`Stop`はtimer停止と診断保存開始のみ。`Dispose`はSemaphoreSlimを破棄する。音声通知wrapperにも明示的Dispose契約がない。SoundReminderNotifierはMediaPlayerを保持し、再生前/失敗時にcloseするが、通常のアプリ終了で`Stop`呼出しを確認できない。

## 通知方法とWindows依存

現行通知はWPF `CustomReminderPopupWindow`。右下に表示し14秒で閉じる。サウンドは任意、MessageBox notifierとfallback adapterも存在する。settings helperは「アプリ内右下ポップアップ」と明示する。Toast関連設定値はAppSettingsに残るが、実装で利用される呼出し箇所を確認できず、Windows Action Center toastの送達実装は見つからない。一方READMEの「Windows通知のON/OFF」は異なる印象を与える（I-026）。Google Calendar popup/email reminderと本アプリ通知は独立し、ToDoのGoogle側reminderは無効化される。

`CustomReminderPopupWindow`はWindows/WPF `SystemParameters.WorkArea`へ配置する。セカンダリmonitorに表示中のアプリと通知popupの位置連携は未検証。MonthEventLayerの予定表示と同様、popupもWindows実機、高DPI、複数monitor、high contrast、screen readerを要する。

## UI/dispatcher/資源

WPF event handlerと`DispatcherTimer.Tick`にasync voidがあるが、主要なevent handlerは`RunUiActionAsync`/`DialogAsyncGuard`で例外処理する。AsyncRelayCommandはexecuteとexception handlerをcatch/finallyする。App deactivation handlerはCancellationToken付きdelayとinteraction guardを用い、modal/drag期間中のreturn-to-todayを抑制する。イベント購読は多くのwindow/dialog closeで解除するが、全UIイベント経路をWindows runtimeで確認していない。多重起動、forced shutdown、suspend/resumeとin-flight sync/backupの統合挙動も未確認。

ウィンドウ配置はJSONにdebounce保存し、画面領域へ正規化する。見つからない/破損配置はlogger後にdefault動作へ戻る。tray date iconは毎分日付を比較し、HICONは`DestroyIcon`、旧Icon/bitmap/graphics等はdisposeする。

## 既存対策と追加検証

|項目|既存対策|残る確認|
|---|---|---|
|多重起動|Local mutex|2つ目から既存windowを前面化しない。Win実機確認|
|開始時の同期|初期化後の自動同期timer|startup failure後の復旧操作/部分初期化|
|timer再入|30秒Timer + SemaphoreSlim|終了時in-flight taskのawait、OS suspend/resume|
|maintenance|timer停止、gate drain、main window無効化|cancel中断/DB書込み失敗/再開状態|
|通知重複|event occurrence key、発火/snooze state、履歴上限|dispatch/state保存間のcrash fault injection|
|通知失敗|例外catch、failure history/last error|未配送通知の有限retryと利用者選択|
|資源解放|HICON/Timer/DI dispose|NotifierのMediaPlayerとin-flight処理|
|テスト可能性|明示now引数、fake notifier、temporary SQLite|`TimeProvider`/clock注入、Linuxで動くpure decision tests|

次の実装設計では`TimeProvider`とpure ReminderDecision service、永続notification intent、Windows delivery adapter、非同期停止/drain、有限retryとdiagnosticを比較する。Windows OS toastのexactly-onceは受入条件にしない。

## Phase 5C–6A–6B追補（2026-12-02、開始HEAD c4b02852）

### 起動・終了 lifecycle の変更

- `ApplicationStartupService`は初期化taskと自動同期をtrackerで所有する。MainViewModel初期化に成功した後の通知初期化失敗は起動失敗として返し、Appのretry/exit選択へ戻る。ViewModel初期化を成功後のretryで二重実行しない。
- トレイ終了はUI dispatcherを同期Waitで塞がず、MainViewModelの検索停止/検索処理・同期データ操作gate・設定永続化gateとStartupServiceの起動/自動同期、Window状態更新、Reminder serviceをawaitする。15秒超過時は利用者に「待つ」か「処理中断して終了」を選ばせる。強制終了選択ではDI dispose/設定flushを行わないため、明示的に結果不明同期を次回照合へ残す。
- Reminder timerはcallback Taskを保持し、前回未完了なら新規tickを積まず、停止時は受付を閉じてcallback/gateをdrain後に診断保存する。通常終了で`DisposeAsync`がtimer/gate/IDisposable notifier（SoundReminderNotifierのMediaPlayer.Stop/Close）を解放する。MainWindow closeは共有reminder serviceを独自Disposeしない。
- 検索の終了後の再受付を抑止し、停止後tracker disposedに対する新規検索を避ける。同期/設定経路全体、MainViewModelの全非同期処理、OS session ending、mutex二次起動からのactivation IPCは未統合/未検証。I-023は改善したが完了扱いしない。I-022のactivationは未対応。

### 通知の耐久性・判定

- `reminder:attempts`をSQLite setting keyへ保存する。通知前に`InFlight`を永続化し、成功後は`Delivered`を書いてから既存fired/historyを更新。再起動時InFlightを`OutcomeUnknown`へ回復し、自動配送対象から除外する。送達結果を断定できない場合は履歴/通知センターに保留表示し、利用者が重複の可能性を確認して明示再通知する。再通知前には元予定の存在、削除、revision、calendar、ToDo完了を検証し、異なれば止める。snoozeは独立した意図的再通知予約として`RetryScheduled`にする。
- 配送結果とSQLite commitを原子的に結合できずexactly-onceは保証しない。InFlight ledger書込み失敗時は配送前に失敗し、結果不明は自動再送しない。履歴50/発火60日の既存保持規則を維持。台帳JSON破損時は空扱いで再送せずfail-closedにする。
- `TimeProvider`が本番ReminderNotificationServiceへ接続され、純`ReminderSchedulePolicy`がCoreから使われる。予定開始、終日9時、期限日08:15、0分通知の既存grace/end判定をCore.Testsで検査する。今回test実行はCoreのpolicyのみ。DST gap/overlap、WPF service clock injection、startup時刻変更、通知の全設定/履歴/Snooze/restore matrixはWindows/runtime受入が残る。
- 履歴画面に配信状態/対象時刻/明示再通知を追加。READMEは「Windows通知ON/OFF」を「予定ごとのアプリ内右下popupと通知音設定」に訂正した。Windows Action Center toast、旧未使用Toast settingの削除/移行、複数monitor/DPI/screen reader/実音声は未検証。

### 同期・監査の追補

OutcomeUnknownのpreview失敗時、複数operationを`SingleOrDefault`で再例外にせず、複数件を明示して確定不可にする。Preview/confirmation両方で現在binding・予定/operation/remoteを再読込し、Google ID重複mappingを確認する。最終SQLite transactionでも別local行へのmappingが存在する場合に確定拒否する。通常Pullが未確定Create intentの安定IDを別ローカル行として先に作る回帰をfake API+SQLiteテストで再現し、intent所有IDはPull適用から除外、marker検証/既存作成処理へ委ねた。失敗時404の自動別ID再送は行わない。

本PhaseのCloud Core.Testsは339 passed / 0 failed / 0 skipped。Release solution Windows cross-buildは0 warning / 0 error。Windows test assemblyはcompileのみで動作未実行。Cloud環境にWindows Desktop runtimeがなく、Google/OAuth実データも使用していない。


## Phase 7A backup/restore通知状態の初期実装（後続Phase 7Cで修正）

初期mergeは同じOccurrenceKeyの安全性rankを優先し、古いDelivered attemptが後からの明示RetryScheduled/snoozeを上書きする不具合があった。Phase 7CでUpdatedAt順と明示snoozeを考慮するよう修正した。復元DB上で同一source event ID・calendar・revisionを照合する制約は継続。

## Phase 7C/8A再確認（2026-12-02）

Restore reminder mergeでは、JSON null/malformed value・不正日時・OccurrenceKey/stateの不一致をrestore前に拒否し、現在DBをswapしない。fired/snoozeをlegacy keyだけで移行せず、復元された同一予定ID・calendar・revisionを持つattempt経由に限定する。同一identityならattempt UpdatedAtを比較し、後からの明示RetryScheduledと未来snoozeを古いDelivered attemptで上書きしない。synthetic testsは新しいsnooze保持と異revision拒否。移動段階ごとのWAL/SHM/DB fault injection、power loss、Windows ACLとfull malformed state matrixは未実施。

二次起動IPCは固定message/CurrentUserOnly/timeout/cancel protocolを追加し、既存window activation callbackが停止状態を拒否する。Cloud protocol testでaccepted/rejected/stopped serverを確認したが、WPF/Windows foreground policy・別session・rapid launch・session endingは未実施。

## Phase 8G Cloud service integration (2026-12-02)

`ReminderNotificationService`の本番ソースを`FavGCalSchedulerClone.Application`へCompile Linkし、WPFを参照せずにLinux上で実行できるようにした。`IReminderRepository`をApplication portとして追加し、本番`CalendarRepository`が実装する。通知I/F、通知履歴・診断model、Google reminder表示formatterも同じApplication assemblyから提供し、既存のnamespace/呼出し側は維持する。WPF popup、sound、tray等はApp側notifier adapterのまま。

`ProductionReminderServiceTests`は本番SQLite Repositoryと本番ReminderNotificationServiceを組み合わせる。正常配送後の`Delivered`永続化と2回目scanの重複抑止、`reminder:attempts`のJSON null fail-closed、InFlight保存失敗時にnotifierが呼ばれないことをLinuxで確認。最新Core.Testsは395件成功。通知とDBの原子性やWindows popup/音声/DPI/実Windowsスリープ復帰は保証・検証していない。

台帳読み込みはJSON null、null row、不一致OccurrenceKey、空event/source/calendar identity、無効enum、default日時、非正試行数を拒否する。壊れた台帳は自動配送されず、既存JSONを消さず、診断にエラーを提示する。なおservice全体の再起動、history write failure、Delivered後の発火状態write failure、snooze/retry、restore/legacy malformed全matrixおよびStop/Dispose raceは未完了。
