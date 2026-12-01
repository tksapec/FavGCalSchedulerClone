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
