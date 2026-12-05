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
