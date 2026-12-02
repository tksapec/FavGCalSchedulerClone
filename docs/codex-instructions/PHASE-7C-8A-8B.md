# Phase 7C・8A～8B：残存機能の完成と全コード監査・総合品質確認
COMMON.md、PHASE-6C-7A-7B.mdを参照し、本書を優先。Cloudで可能な実装・監査・合成試験・性能測定・クロスビルド・配布確認を全て完了後にローカルCodexへ引継ぐ。Windows固有の実行確認は別受入ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。確認不能なモデルは断定しない。途中確認不要。

## 1. 基準と作業方式
renewal/develop開始SHA 46a7fc017a27f5f84693f64fd8470edf106f8e10、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時remote、作業ツリー、AGENTS.md確認。指示branchは参照専用。前回Core 347件成功、Release cross-build警告/エラー0。基準監査282件中33完了/115部分/134未調査。
今回はA=バックアップ/セキュリティ残存修正、B=単一インスタンスactivationと検索data pagingの実装、C=独立した全コード監査バッチ、D=総合回帰と残件の整理。Cを付随作業扱いにせず、作業枠を確保。A/B未完を理由にCを停止しない。過去の実装/調査/試験を最大限再利用。各完結sliceをcommitし、抽象的な提案・台帳更新だけで終了しない。

## 2. A：Phase 7C バックアップ・セキュリティ残件
### A1 通知状態の復元整合性（優先）
開始SHA BackupService.MergeRestoredReminderStateAsync(357～490)はattemptをsource event ID/calendar/revisionで照合するが、reminder:firedはkey union、reminder:snoozedはkeyごとの遅い時刻を採用しており、同じidentity検証を行わない。ReminderStateSafetyRankはDeliveredをRetryScheduledより常に優先し、後発の利用者による再通知予約を失う可能性もある。具体的な発生条件をfixtureで確認して修正。
- occurrence keyの生成・旧形式、source identity、calendar/account/DB由来、revision、通知時刻/設定、deleted/完了ToDo、generated occurrence、snoozeとattemptの時系列を実コードで照合。正当な配送済み状態を保全し、異版や別DBの不明状態を確定済みへ変換しない。後発の明示snooze/RetryScheduledを過去Deliveredだけで消さない。関連状態の一貫したtransaction、結果不明と利用者解決を実装。確認できない旧keyは保守的な扱いと理由を明示し、無条件unionも全削除も避ける。
- JSON null、不正日時・未定義state・keyと値identity不一致、revision相違、旧backup、別calendar、移動・削除済み/完了、DB write故障、復元後の通知再評価を実SQLiteで検証。最新通知台帳の破損時に自動重複配送しない。可能なら本番通知判定/台帳処理をWPF非依存化し、既存Windows durability testsの実動作部分をLinuxで実行。既存形式互換と前回復元テストを維持。
### A2 復元と配布の故障注入
- ZIP/manifest/DB上限、duplicate entries、bounded copy、容量確認を維持。archive全体4 GiB+64 MiB/DB4 GiB等の現定数を検証し、entryの宣言値だけで安全としない。DB・WAL・SHM swapの各失敗地点を小さな合成DBと注入可能なfile operationで試験。OS強制終了とディスク故障の実機試験は別。現backupを壊さないこと、rollback失敗の残存ファイルと復旧方法を明示。書込み中の保守gate/restore/通知・同期の停止を維持。無関係DBを削除しない。
- publish-release.ps1の前回変更を実際に検証する。CloudでPowerShellがなければ、許可範囲で公式配布物による一時pwsh環境の利用可否を一度確認し、利用可能なら構文parse・隔離出力で試験。ネットワーク/権限制約時は同じ成果物契約を満たすpure helper/既存dotnetコマンドでFDD/SCD win-x64を生成し、hash manifest/license metadata/ファイル内容を検証。PowerShell本体とWindows実行未検証を区別。自動復旧するpublish.previousが正常・同一productの成果物であることを確認し、時刻順だけの不明なdirectory採用/削除を避ける。旧出力保全、abandoned mutex、交換中断、cleanup失敗を合成試験。生成物は一時dir、Gitへ巨大バイナリを追加しない。
### A3 ログ・依存・認証
- FileAppLoggerは例外本文/stack traceを除いたが、context/infoに任意文字列を渡せる。実call sites、Google SDKのerror、診断CSV、通知LastError、Debugを確認し、secret/PIIを含まない型付き要約を使用。共有用診断の既定最小化、明示的に詳細を含める場合の警告、log rotation/総量/保留情報保存の安全性。既存利用者が必要な画面情報まで消さない。合成secretで漏えい回帰確認。
- 依存台帳7 project/121行に対してNuGet CLIの前回記録は6 project。solution外SearchBenchmarksを含む実対象一覧と全projectのadvisory照合結果を確認し、未照合は明記。以前のfeedを無駄に再取得せず取得日時/根拠/対象を整合させ、必要な未確認分を公式feedで確認。Action tag固定化は公式commit確認できる場合のみ変更、Actions起動なし。
- OAuth固定personal-user keyについて、既存binding guardを維持し、credential/client変更・clear/re-auth・token store並行操作を合成試験できる境界へ分離。追加scopeや複数account方式を無断導入しない。明示的保護なしの秘密情報出力禁止。DPAPI/ACLはWindows受入。任意backup暗号化は標準方式、安全な鍵管理/認証失敗/互換性を確認できる場合のみ実装。自作暗号を避ける。安全性未達なら平文注意を維持し未実装と記録。
Aは小sliceでcommit。A1とA2を優先し、未完を具体化。

## 3. B：長期残存機能を完成させる
### B1 単一インスタンス再表示（I-022）
これまで未着手。現App.xaml.csのLocal mutex失敗枝→MessageBox→Shutdownを、同じWindowsユーザー/session内の既存インスタンスへ固定activate要求を送る経路へ変更。NamedPipeServerStream CurrentUserOnly等の適切なACL、session/user scope、bounded protocol/timeout、起動途中・終了中・mutex abandoned・IPC失敗fallback。任意commandや外部接続を受け付けない。一次側はdispatcherでShowMainWindow、二次側はDB/DI/timerを初期化しない。foreground制限で必ず前面化できると保証しない。純.NET IPC合成試験（成功、重複、timeout、不正入力、cancel/stop）とWindows adapter cross-build。本番Appへの接続まで完成させる。既存終了drainを維持し、一般例外/timeout後に稼働中サービスをdisposeするraceを確認。
### B2 data paging（I-009）
既存の詳細UI pagingは完成。CalendarEventSearchServiceはLoadAllEventsAsync/LoadEventsAsync→全展開→全件sort/materialize、IEventRepositoryは全件list。今回は実DB側のchunk/stream候補取得を本番の通常予定検索に導入することを具体的目標とする。
- 同一read snapshotの候補をcalendar/time条件でbatch取得し、通常予定を逐次filter、安定したStart/Title/IDの順序を維持する。文字列比較のCurrentCultureIgnoreCase、文化差、期間/ToDo/visible calendars/day directive、終日とoffset、単発All範囲を保つ。DBの照合順と.NETの件名sortを同一と仮定しない。全件materialize回避の方法としてbounded top-K/外部一時検索snapshot等を比較し、実装できる小sliceを選ぶ。長期read transactionがWAL/restoreを妨げないよう寿命/取消/解放を制限。結果snapshotを保持する場合は無期限・無上限にせず、検索世代/DB更新・restore・identity/revisionを検証。recurrence関連情報は漏れなく取得して削除/移動例外を正しく処理。既存50,000 work budgetを保つ。
- 初回page/次page/総数/部分結果/選択一括操作を既存UIへ接続。全件コピーが残る経路をdata paging済みと称さない。recurrenceを含む全経路の実装が難しい場合、通常予定のみの合成条件で安全なproduction sliceを作り、他経路は正確な既存fallbackを維持し未達を明記。FTSを無理に採用しない。
- 実SQLiteの1k/10k/100k件で旧経路との結果一致、連続page、同時編集/削除/restore、cancel/reader解放、初回page時間/全件時間/alloc/peak memory（可能なら）、日本語短語・繰返し密度を比較。benchmark fixtureを再利用しsample数を記録。UI pageのみの測定をdata paging性能と混同しない。
B1/B2独立commit。どちらかの未達で他方やCを停止しない。

## 4. C：Phase 8A 独立監査バッチ（今回の主作業の一つ）
基準282パス、33完了/115部分/134未調査。134未調査の内訳はApp Models14、Repositories3、Services21、ViewModels9、Views2、Data1、Tests77、docs/superpowers6、.gitignore1。合計を開始時再確認。新規/変更ファイルはDELTA台帳を利用。
- 今回は未調査のApp側50ファイル（Models/Repositories/Services/ViewModels/Views/Data）と.gitignoreを優先し、実読解を進める。小型DTO/interface/helperは利用箇所・既存test・境界/契約を照合して完了判定。特にAppSettingsNormalizer、MainViewModel.Settings、JapaneseHolidayService、WindowPlacementService、AsyncOperationGate、ApplicationInteractionGuard、各notifier、Bulk関連、GoogleCalendarExportCompareService、設定/取込dialogを重点監査。外部入力、日時、非同期/資源、設定互換、privacy、エラー処理、境界/競合、正常/異常試験を確認。機械的にファイルを一覧化しただけで完了としない。
- 関連する未調査Testsから対応する本番コードのassertionを実読し、source文字列検査・動作試験・Windows限定・不足を区別。可能なら既存fixtureをCore.Testsへ移しproduction behaviorを実行。テスト数の増加のみを目的にしない。
- 部分調査115件から今回の変更/関連ファイルを再読し、残観点が満たせれば監査完了へ昇格。Windows実行が必要な場合でも静的監査と実行検証の状態を別欄に管理し、静的完了を妨げる理由にしない。ただし未読箇所/未確認依存を残して完了と称さない。実読根拠（関数、対象版、確認観点、test、残課題）を台帳へ短く記録。前回完了判定と矛盾しないよう定義を明確化。
- 全51非test優先ファイルを目標にし、時間制約時は実際の読解済み範囲と次回先頭パスを明示。途中で高リスク問題が見つかったら再現→最小修正→回帰試験。広範な設計変更は別sliceに隔離。残り77 test/6 docsと部分調査は次回以降の独立監査バッチへ。資料を重複生成しない。
C独立commit。件数だけを達成する形式監査禁止。実際の監査完了と未調査削減を優先。

## 5. D：Phase 8B 総合品質・残課題の閉鎖計画
- ISSUE_REGISTER.csvの全件を現実装/試験に照合し、Cloudで未実装、Cloudで試験未実施、Windows実機のみ、仕様判断/制約で保留、完了を分ける。特にI-002/004の同期（復元/孤児/移動/複数operation/recurrence split/restart/真のfield競合/ETag/CAS）を現コードで再確認し、前回試験を再利用。重大なデータ損失リスクが残る場合は安全保留または最小修正。未完の全関数と具体的な合格testを記録。I-025等のUI accessibilityもCloud実装/Windows受入を分ける。全未達を抽象的に繰返すだけにしない。
- 最新PROJECT_STATUSの冒頭が古いままなら最新実績と明確に整合。歴史記録を消さず、監査台帳と依存台帳を更新。Cloudでできる未検証（PowerShell導入可能性、file fault injection、通知実SQLite、IPC、paging、合成API）をWindows専用へ誤分類しない。
- 各slice関連test、最終Linux全Core suite（347件基準）、Release solution cross-build、git diff --check、migration/backup/restore/rollback、可能なFDD/SCD publish・manifest/hash検証、Windows test compile、監査根拠確認。実ユーザーDB/OAuth/実Google API/Actionsは禁止。main変更/PR merge/release禁止。独立commit [skip ci]、可能ならci.skip付きPush、remote SHA確認。
- 最終報告：各sliceの実装/試験結果・完了可否、通知復元整合性、IPCと検索data pagingの実適用範囲、配布検証、監査完了/部分/未調査の実数と新規分、残件の関数/テスト、Cloud残作業とWindows専用受入、commit/Push。Cloud残作業がある限りローカルCodexへ移行しない。次回は未調査/部分調査の残バッチと優先度高の同期・データ保護・UI/検索の閉鎖を続ける。