# Phase 9J–9K Cloud closure results

作業開始時点は `renewal/develop` @ `24da3da9d011b57ef2671910fa616c5d90a03b20`。指示書は `renewal/instructions` @ `99de55ebeecb968cefad7627f4b9f74ac9ed4180` から取得し、参照専用とした。Google実データ/OAuth、実ユーザーデータ、GitHub Actionsは使用しない。

## J1 — インポート確定と保存後処理

- `ConfirmedImportWorkflow` のasync validation完了後、呼出し元の `SynchronizationContext` が失われて後続callbackがworker threadで動くことを再現。専用pumping context testは修正前に失敗し、context捕捉を維持する修正後に成功。
- 予定データcommit後に行う設定sidecar適用、ObservableCollection/カレンダー選択更新、設定保存、再読込、画面更新を個別のpost-commit actionとして実行。各例外を安全な警告へ変換し、後続actionを継続する。durable event save後に「取込が失敗した」と誤認させて再取込を誘発しない。
- Google照合Pullは取込とは別にローカル既存予定/同期状態を更新し得ること、照合中に移行元が変わった場合は取込を中止しても完了したPullは残り得ることを最終確認dialogに明示。
- 合成DB故障注入: Core postcommit test群を実施。Core全体 **502 passed / 0 failed / 0 skipped**。Windows Release target solution/test cross-build **0 warning / 0 error**。LinuxではWPF runtime caller testは実行していない。
- 対象差分: `ConfirmedImportWorkflow.cs`, `PostCommitActionRunner.cs`, `MainViewModel.ImportExport.cs`, `MainWindow.xaml.cs` と関連Core/Windows test。

残るJ1検証: cancellation/logging failureの専用caller fault-injection、Windows実機のdispatcher/UI操作。Cloud LinuxではWPF実行不可。詳細なJ/K結果は作業を継続して追記する。

## J2 — restore coordinationとSQLite handle

- 2つのrestore lease所有者A/Bで再現。AがDispose後にBがintentを獲得し、Aの2回目DisposeがBのintentを削除して新規接続を許す不具合を確認。lease streamを実際に交換できたときだけintentを削除するよう修正し、二重Dispose回帰testでBが保持中の接続拒否を確認。
- Open後の設定失敗を注入し、SQLite Closed通知中にbarrierを置いたままrestoreが待機することを確認。native connectionがClosedになる前にleaseを解放しないようfailure cleanupを順序化。Close自体が不完全ならconnection leaseを残し、restoreをfail closedにする。
- 合成DBのJ2追加Core全体 **504 passed / 0 failed / 0 skipped**。restore/child-process tests Release **5/5**、Debug **5/5**。Cloud Linuxのprocess/file-lock試験であり、Windows ACL/share-mode実機の保証ではない。
- 対象差分: `DatabaseRestoreCoordination.cs`, `CalendarRepository.cs`, `DatabaseRestoreCoordinationTests.cs`。

## J3 — 繰り返し予定例外検索と割当

- `RecurrenceExpansionService` は各masterごとに全exceptionを再走査し、さらにGroupBy/OrderByでoriginalStartごとのwinnerを作っていた。calendar IDとlocal/remote parent keyからsource indexを作り、系列該当exceptionだけを元のsource順で統合する。winner辞書は1回走査し、`UpdatedAt`が同値なら従来の安定sortと同様に先頭recordを維持する。
- 正確性: local ID、remote ID、同一calendar内のsource key重複、同一UpdatedAt tie、別calendarのremote ID衝突、削除/moved/orphan例外、malformed rule fallback、date/DST、出力順、検索結果、キャンセル、共有work budgetの既存回帰を確認。J3のequal-UpdatedAt duplicate winner testと両parent keyが同じmalformed fallback重複testを追加。独立レビューで同一keyの二重index問題が指摘され、修正前testが2件のexceptionを検出、重複index防止後にpass。
- 比較条件: Linux x86_64 Cloud、Release、3,000 daily series + 6,000 synthetic exceptions (9,000 source rows)、9,000 output events、2 warm-up、5計測反復。同じデータ生成コード/SDK/runtime、test hostで修正前後を測定。修正前 `min/median/max=147.50/184.98/279.51ms`, median managed allocation `96,333,520 bytes`。修正後は独立5反復runが `99.81/116.84/153.09ms`, `95,790,960 bytes` および `104.18/125.48/130.38ms`, `95,737,360 bytes`。run中央値は約32–37%低下し、割当は約0.56–0.62%低下。合成入力/共有Cloud hostに限る結果であり実負荷の保証ではない。
- Core **506 passed / 0 failed / 0 skipped**、Release Windows-target solution/test cross-build **0 warning / 0 error**。本番コードのWPF実行はWindows実機受入に残す。
- 対象差分: `RecurrenceExpansionService.cs`、linked recurrence test群、および `RecurrenceExpansionPerformanceTests.cs`。
