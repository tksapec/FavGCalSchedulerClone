# Phase 9G 補足：ChatGPT修正候補の検証と追加指摘

> Superpowersのreceiving-code-review、systematic-debugging、test-driven-development、executing-plans、requesting-code-review、verification-before-completionを適用する。

COMMON.mdおよびPHASE-9G-REVIEW-REMEDIATION.mdを参照。本補足は重複実装を避けるための追加条件。基準 renewal/develop 352ff3a790953b3694b2b465987031084a40a609。参考候補 renewal/chatgpt-review-repair b8a56a02505efeaa06d9dd1b16f841e073eff803。候補のdocs/renewal/CHATGPT_REVIEW_REPAIR_CANDIDATE.mdも参照。候補は未ビルド・未テストであり、merge/cherry-pickで一括採用しない。必要な変更のみ現行コードと照合し、再現・検証して実装する。モデルはPhase9Gの既存指定に従い、利用不可・確認不能なら報告する。

## Task 1 候補差分の検証
- [ ] R-001〜003: PowerShell7 guard、legal/terms.txt、root/nested同名LICENSEのfixtureを検証。大小文字のみ異なる名前、既存接尾辞、同一sourceの重複、欠損・外部path拒否、manifestの全path/hash、既存出力保護を確認。候補fixtureの引数と戻り値を実コードに照合。
- [ ] R-004: ordinal HashSetによるID照合。候補の67,081条件一致はJSモデルでありC#実測ではない。既存の重複、空、欠損、余分、大小文字差、不一致intent、既存ID衝突、rollbackをC#テストで確認。1k/10k/25kで事前検証とDB書込みを分離測定。性能改善に無理なREDを要求しない。
- [ ] R-008: ReminderNotificationService.cs:310-313、320、539。DB load、ExpandForRange、候補処理、新規delivery attempt開始前へ取消伝達。InFlight保存後の取消は既存の結果不明保留を維持。ProductionReminderServiceTests.csの候補fixtureは通知窓を確認し、同一時刻または有効通知窓で再試験。token一致、取消時通知0、次回通知1、ledger整合をassert。Stop/Start/Pause/timer/CTS所有関係も追跡し、決定的barrierで再現した競合のみ修正。候補は停止時の無制限待機や大量展開を解消したものではない。

## Task 2 R-013 繰り返し例外照合の性能・正確性
RecurrenceExpansionService.cs:20-48,67-90,135-160。masterごとに全例外をWhere(BelongsToMaster)で走査する。calendar IDとlocal/Google IDの照合を保持したindex化を検討。例外数×master数の負荷を測定。別calendar同一ID、local/Google別名、同一OriginalStart重複、削除master/例外、移動例外、孤児、malformed/打切りfallbackを試験。結果のID・件数・時刻・順序を比較。誤表示を再現した場合は修正し、性能改善と区別。既存表示上限を通知に流用しない。

## Task 3 R-014 通知候補の反復検索
ReminderNotificationService.cs:513-545,575付近。dueNotifications.Remove、candidateDiagnostics.FindIndex、expandedEvents.Firstの反復を測定。OccurrenceKey/ID重複の成立条件を確認し、同一チェック内での重複発火が再現する場合はledgerを含め最小修正。単純ToDictionaryで重複例外を発生させない。複数reminder、ToDo、snooze、Delivered/OutcomeUnknown、通知順序を維持。高密度繰り返しの取消・負荷はR-008と統合して検証し、通知漏れを許容する上限追加は禁止。

## Task 4 R-015 通知診断の機密情報
ReminderNotificationService.cs:235-250,960付近。例外全文とMessageの保存・伝播を確認。診断DB、共有export、UI、Debug出力を区別し、合成秘密文字列、パス、予定本文を含む例外で漏えいを確認。実際に共有される経路を優先し、安全な分類・利用者に必要な情報を残す。既存エラー判定テストを意味のある形で維持。未再現の懸念を確定不具合としない。

## Task 5 既存指摘の補足
R-009 MainViewModel.ImportExport.cs:75-87でatomic save後にRefreshCalendarAsyncをawaitすることを確認済み。UI callerのcatchまで追跡し、保存済みを失敗と誤認する場合は保存結果と表示更新失敗を分離。故障注入でDB件数、通知、再取込なしを確認。旧FavGCal取込も同様に確認。
R-012 CalendarRepository.OpenConnection:2183-2216にもjournal guardが存在する。初期化時のみと誤認しない。別instance/processのTOCTOUは未再現。既存maintenance/IPC保護を維持。
R-005/006/007/010/011は既存指示に従い検証し、根拠のない修正を避ける。

## 完了条件
既存Phase9Gの全条件を維持。各taskで再現・反証→最小修正→対象テスト→差分レビュー→独立commit。Core469基準、Windows cross-build/test compile、PowerShell fixture、FDD/SCD実発行・hash、git diff --check。実行できない項目を成功扱いしない。Phase9F未完了範囲を明記し、全体レビュー完了を偽らない。既存台帳更新、検証済み変更のみrenewal/developへ非force Push、[skip ci]と可能ならci.skip。main、候補ブランチ、指示書ブランチを変更しない。Actions、PR、公開、実Google/OAuth/実データ、ローカル移行禁止。日本語で指摘別結果、実測、SHA、残件を報告しChatGPTレビューを待つ。
