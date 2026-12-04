# Phase 9G：独立レビュー指摘の検証・修正計画

> Superpowersのreceiving-code-review、systematic-debugging、test-driven-development、executing-plans、verification-before-completionを利用可能な範囲で実際に適用する。

対象 renewal/develop 352ff3a790953b3694b2b465987031084a40a609。製品コード基準 a1e2661f91ba3551c4b0131f587154ab8908320f。main ec1ebc34f290ef42844c4c852f7da2057bd3255a。COMMON.md、PHASE-9F-INDEPENDENT-FINAL-REVIEW.md、docs/renewal/FINAL_INDEPENDENT_REVIEW.md参照。本書優先。GPT-6.2 Terra・軽を指定、無断変更禁止。実設定が異なる場合は報告し、確認不能を成功としない。Superpowersの使用実績を記録。
前回独立レビューは1/382完了、部分調査あり。今回ChatGPTも全382ファイルの10回通読を完了していない。以下は現行sourceを部分照合した具体指摘・仮説であり、動作再現は未実施。全体安全性やP0/P1不存在を保証しない。まず各指摘を実コードと既存testで反証し、成立するものを修正する。未成立の指摘を無理に実装しない。各taskは再現test→失敗確認→最小修正→成功確認→独立commit。調査のみの項目は根拠を記録。独立taskは途中の障害で停止しない。

## Task A 配布（R-001～003）
R-001 scripts/publish-release.ps1:1-8,179、ReleaseLicenseMetadata.ps1:232、README.md:158。GetRelativePathはWindows PowerShell 5.1非対応。PowerShell 7を明示し、出力変更前にversion guard（#requires -Version 7.0等）を置く。README/受入手順とfixtureを整合。5.1実行はWindows受入に分離。
R-002 ReleaseLicenseMetadata.ps1:153-171,212-213。license type=fileの検証済み指定ファイルlegal/terms.txtを本文と認識せず失敗。合成nupkg fixtureで再現し、検証済み指定file自体を本文と扱う。欠損・外部path拒否を維持。
R-003 同:225-234。異なるsourceのbasenameが同一ならCopy-Item -Forceで上書き、先に記録したhashと最終fileが不一致。nested licenseとroot同名文書をfixtureに追加。相対path保持または決定的な衝突回避、全manifest文書path/hashが最終実体と一致することをassert。異なる文書を黙って捨てない。既存旧出力保護、FDD/SCD apphost/runtime notice、18依存UNKNOWN0を維持。PowerShell fixture、本番script両方式、全checksum再検証。

## Task B CSV/DB（R-004、R-009、R-012）
R-004 CalendarRepositoryAtomicWriter.cs:20-42、MainViewModel.ImportExport.cs:60-80。expectedNewIdSet.Any→items.All、operationsByEventId.Keys.Any→items.Allの二次計算量。最大25,000行でそれぞれ最悪約6.25億比較規模。ID HashSetを一度構築し、既存の重複・空ID・expectedNew完全一致・intent対応検査の意味を維持して線形化。1k/10k/25k合成データで比較、実際のSQLite transaction時間と事前検証時間を分ける。cancel、重複、既存ID、intent conflict、rollback回帰。
R-009 MainViewModel.ImportExport.cs:75-86。atomic save成功後RefreshCalendarAsync失敗時に呼出側が取込失敗と誤認し再取込する可能性。実callerのcatch/refresh契約を確認。成立時は保存確定と画面更新失敗を分離し、保存済み件数を正しく通知。DB成功後に自動再保存しない。故障注入で件数不変。
R-012 CalendarRepository.cs:123-132,各OpenConnection、BackupService.cs:150-220、DatabaseRestoreRecoveryJournal.cs:23-60,62-127。InitializeAsync guardと既存RepositoryのOpenConnection/maintenance gate、別instance/processの競合境界を追跡。marker後の既存reader/writerがDBを新規作成・変更できるか合成fixtureで確認。正規restore自身のアクセスを壊さず、実際に再現した危険だけ修正。既存4境界child-process試験を再利用。実OS電源断/ACLは別。

## Task C 同期・認証（R-005、R-010）
R-005 GoogleCalendarApi.cs:33-51、ProtectedFileDataStore.cs:48-59,108-111、MainViewModel.Settings.cs:119-176。固定personal-user key、JSON path変更でbinding再確認のみ。同一pathのclient ID差替えも含め、SDKのcached token再利用・refresh・primary bindingの実契約を合成credential/fake HTTPで確認。異なるclientに古いtokenを使う経路が成立する場合は既存client_secret方式/scopes/DPAPI/既存token互換を保った安全な再確認/移行を設計。既存tokenの無断削除、追加scope、複数account化禁止。仕様判断が必要なら保留。
R-010 GoogleSyncFailureClassifier.cs:29-43,74-82、GoogleCalendarSyncEngine.cs:3148-3212,3400付近。operation文字列のContainsでwrite/create分類する。全callerの実operation値とHTTP methodを照合し、writeがread扱いになるケース、TaskCanceledExceptionと明示cancelの区別を確認。成立時は型付きoperation種別/明示的contextを最小導入し、結果不明writeの安全保留を維持。GET/list/POST/PUT/DELETE、401/403/429/5xx/timeout/cancel/409/410/412の既存fake SDK試験を拡張。新ID POST、無条件上書き、SDK retry重複禁止。

## Task D 検索・繰り返し・通知（R-006～008）
R-006 LatestSearchRequestCoordinator.cs:11-105、MainViewModel.Search.cs:213-239。CancelとDisposeの競合、Token取得、callback例外、generationとUI publicationの間の競合を実callerと照合。既存ObjectDisposedException対策を認識し、TCS/barrierで再現できる不具合のみ修正。latest-wins、取消後の古い結果/ボタン状態、dispose後のpublicationを確認。
R-007 RecurrenceExpansionService.cs:27-99,100-155。10,000/50,000 work budgetはsingleton/exception数やseries×exception走査の全体上限ではない。上限超過時のfallbackとmalformed fallback、moved exception、削除例外、孤児、全日・DSTを合成比較。既存仕様の部分表示警告を維持。正しい例外を消さず、予算の意味を明確化。実際に誤表示する場合のみ修正。
R-008 ReminderNotificationService.cs:310-313、RecurrenceExpansionService.cs:10-15。通知は31日windowでint.MaxValue展開、取消token未渡し。高密度seriesのCPU/alloc/停止待ちを合成測定。通知候補の安全な事前絞り込み、逐次処理、取消/再開可能な分割を検討。単純なdisplay cap流用で通知を欠落させない。moved exception、ToDo、複数reminder、snooze、Delivered/OutcomeUnknown、shutdown/restore maintenanceの契約維持。通知時刻の一致と重複なしをassert。性能改善を無制限に拡大しない。

## Task E UIA（R-011）
MonthEventLayer.cs:600-673。child peerが同一FrameworkElement ownerを持つ、selection null時の通知、bounding rectangle/focus、Invoke/SelectionItemのDispatcher契約を実callerと既存Windows testで確認。静的に確定できる欠陥のみ修正、Windows UIA実行は受入へ。keyboard/selection/peer identityの回帰testを追加可能な範囲で実施。

## Task F 残る独立レビューと終了条件
全追跡ファイルの一覧を固定SHAから作成し、Phase9Fの未確認範囲を責務単位で分割、実ファイル・呼出経路・testを確認。既存381/381監査は索引として使用し独立レビュー完了に流用しない。アーキテクチャ/旧main互換、同期、DB、日時、検索、UI、通知、security/distribution、test/docs、横断反証の10観点で確認記録を残す。全ファイルを10回読んだと偽らない。今回の12指摘以外に確定したP0/P1や既存機能不具合があれば根拠・再現・最小修正を独立sliceで実施。任意拡張は別提案。レビューの未完了を隠さず、ファイル単位の完了/部分/未確認を記録。前回FINAL_INDEPENDENT_REVIEW.mdは保全し、FINAL_REVIEW_REMEDIATION.mdに結果を追加。
Core469基準、Windows Release cross-build/Windows test compile、PowerShell fixture、FDD/SCD本番scriptとhash、git diff --check、変更箇所と影響範囲監査、台帳整合。実Google/OAuth/実ユーザーデータ禁止。main/PR merge/公開/署名/Actions禁止。指示書参照専用。各独立commit [skip ci]、ci.skip可能時使用、remote SHA照合。モデル・Superpowers実績、指摘別再現/反証/修正/未確認、実行test、残存レビュー範囲、引継ぎ可否を報告。未完了のままローカル移行しない。