# Phase 9I — データ保全・同期・認証・診断の残課題

## 基準・目的
- 開発対象: renewal/develop @ ea1c4834260e0bbf94bf98ce3f372c1f5e413c33。
- main: ec1ebc34f290ef42844c4c852f7da2057bd3255a。候補 renewal/chatgpt-review-repair は参照のみ。指示書ブランチはマージしない。
- COMMON.md、Phase 9H指示書、docs/renewal/PHASE_9H_RESULTS.md、FINAL_INDEPENDENT_REVIEW.md、FINAL_REVIEW_REMEDIATION.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、WINDOWS_ACCEPTANCE.mdを読む。R番号重複に注意し、ファイル・関数・根拠節で識別する。
- 9Hは8コミット・24変更ファイル、Core479件成功、Windows Releaseクロスビルド0警告/エラー、restore probe Debug/Release各5件、PowerShell fixture成功との報告。ChatGPTは差分および主要callsiteを静的レビューしたが、再実行していない。全体独立レビューとWindows受入は未完。
- 今回はデータ保全優先。以下I9-01〜07を独立sliceで進める。再現/反証→最小修正→対象検証→差分レビュー→個別commit。重大欠陥優先。未再現・制約・残件を明示し、無理に設計変更しない。
- GPT-6 Luna・低（軽）を原則とし、必要時のみ中。別モデル/上位モデルはユーザー明示許可が必要。サブエージェントも同じ制限。実際の設定を独立確認できない場合は未確認と報告する。
- Superpowersの実体を確認し、using-superpowers、systematic-debugging、receiving-code-review、test-driven-development、executing-plans、verification-before-completion、利用可能なreview skillを適用。存在しないskillを使用済みとしない。無制限の委任・重複監査禁止。
- AGENTS.md、remote、HEAD、clean状態、SDK、worktree、既存差分を確認。実Google/OAuth、実ユーザーDB、token/client_secret、実アカウント使用禁止。合成データのみ。既存client_secret.json＋OAuthブラウザ方式、scope、token保存場所、DPAPI CurrentUser、既存DB互換を維持。main・候補・指示書の変更、PR、release、公開、署名、Actions、force push禁止。全commit [skip ci]。利用枠が厳しい場合も完了sliceを保全し再開位置を記録。

## I9-01 H-01再レビュー：解析確認・副作用境界（高）
静的根拠: App/Views/Dialogs/FavGCalImportDialog.cs:92-139 の取り込みボタンは解析必須でない。MainWindow.xaml.cs:1570-1603 はGoogle作成可否を尋ねた後、Analysis nullなら再解析するが、その解析結果や除外件数を表示して再承認しない。解析中の連打/フォルダ変更もgeneration guardを確認する。App/ViewModels/MainViewModel.ImportExport.cs:100-144は入力ハッシュ確認より先にAvailableCalendars変更、ApplyFavGCalSchedulerSettings、SaveOAuthPathAsync（設定永続化）、条件付きPullAsyncを行う。MainViewModel.Settings.csのSaveOAuthPathAsyncは設定snapshot全体を保存する。入力不一致時に「再解析」停止しても既に設定/DBが変わり得る。旧設定保存後のwarning分類も実際の順序と不一致の可能性あり。
- 合成データとfault injectionで、未解析、解析中、A→B変更、同一path改変、解析失敗、取消、部分不正、0件、異なる解析の遅延完了、対象folder/file set変更を検証。UIの確認が無い経路を塞ぐ。解析結果・除外件数・対象calendar/Google作成方針を明示し、同じsnapshotに対する承認を要求。キャンセルは取込由来のDB/設定/Pull/create intent変更なし。既存の明示的OAuth設定・認証操作とは区別する。
- 設定/Pullの前に確認済み入力を検証する。後段の変更検知も残す。承認済み不変snapshotの採用と最終検証の契約を明確にし、変更時に先行Pull/設定が済んでいた場合の通知・保全も考慮。設定の先行保存とpost-commit保存を整理し、真の保存失敗と保存後warningの意味を一致させる。必要以上に取込全体を再設計しない。Google書込みは実施しない。
- production経路をCoreで試験可能な範囲は実行し、Windows caller試験はcompileとruntime未実施を区別。旧H-03回帰を維持。

## I9-02 H-01再レビュー：snapshot整合・パーサ資源境界（高）
App/Services/FavGCalSchedulerImportService.csのDiscoverCalendars→CreateSourceCalendar→ReadHeaderは別のFile.ReadAllBytesを行い、その後AnalyzeAsyncでSHA計算、parser読込を行う。ヘッダ由来calendar key/display名と実際のparsed hashが異なる版に由来し得る。EnsureConfirmedInputsUnchangedAsyncはfile setとhashを確認するが、parse前のヘッダ整合は保証しない。ImportAsyncは確認済みParseResult.Events内の可変CalendarEventを直接書き換える。FindEventPositionsは候補を日時/タイトルでfilterするため全破損検出ではない。
- 合成ヘッダ差替え、途中変更、再利用/二重確定、parse例外/hash失敗、読み取り不可、空の正規ファイル、正常空欄/省略フィールド、UTF-16不正、0-length IDと破損ID、ToDo trailer、切断、異常recordの前後の正常recordを検証。既存fixtureと旧実装の受入形式を比較し、互換性を維持。ヘッダ・record・hashを同一の読取snapshotに結び付ける。分析から取込へのオブジェクト所有権/再利用を明確にし、再実行で無断上書き・二重intentを生じない。
- File.ReadAllBytes/同期ヘッダ読み取り/候補全配列の資源消費と取消待ちを確認。現行正常ファイル規模に配慮して合理的な上限・安全な拒否/警告、キャンセル可能な走査を検討。無根拠な固定上限で既存利用を壊さない。全破損検出を主張しない。警告には生の予定本文・秘密・不要な絶対path/例外詳細を出さない。正常ファイルを誤拒否しない回帰と安全保留を確認。

## I9-03 R-005 OAuth/account binding（高）
FINAL_REVIEW_REMEDIATION R-005/I-007。App/Services/GoogleCalendarApi.cs、設定更新とbinding確認経路、token store/SDK再利用条件を実コードで追跡。同一pathのclient JSON差替え、別client ID、同じclient ID、破損/消失、既存token、未確定binding、取消、並行認証、旧token再利用で異なるアカウントへwriteしないことを合成JSON/fake token store/APIで確認。秘密を記録しない。必要ならclient identityの安全な識別子で再確認を要求し、既存認証方式・scope・path・DPAPIを維持。実OAuthは不要・禁止。証拠の無いtoken自動削除、強制再認証、認証方式変更をしない。Windows/実OAuthのみの残件を分離。

## I9-04 R-012 cross-instance restore（高）
BackupService、CalendarRepository.InitializeAsync/OpenConnection、maintenance gate/restore journal、single-instance/activationの境界を読解。別Repository/別processがmarker確認直後に接続・writeし、restoreがswapへ進むTOCTOUをTCS/barrierまたは合成child processで再現/反証。DB/WAL/SHM、active read/write、journal、rollback、crash、同時restore、待機取消、失敗時fail-closed。既存lock順序を保持しdeadlockや恒久lockを導入しない。必要なら協調ロック/プロセス間排他を最小限検討、互換性・OS制約を記録。無関係なDB削除禁止。既存H-05の実行中assembly probeとatomic writer試験を維持。OS固有ACL/file lock/power lossは別途受入。

## I9-05 R-006 CTS lifetime（中〜高）
Core/Services/LatestSearchRequestCoordinator.cs、App/ViewModels/MainViewModel.Search.cs、AsyncOperationTracker、呼出元を確認。H-04の検索語無効化は妥当だがWindows実行未実施。開始/取消/Dispose/token取得/完了/新query/年・view変更/終了の競合をTCS barrierと決定的テストで再現/反証。最新generationのみpublish、旧選択とpage reset、明示検索、例外観測、全owned task drain、CTS dispose責務を守る。Cancel/Disposeのraceを握り潰すだけの修正禁止。WindowsのUI thread/bindingは受入に残す。

## I9-06 R-010 sync failure classifier（中）
Application/Services/GoogleSyncFailureClassifier.cs、GoogleCalendarSyncEngine、SDK adapter、sync UI/診断の全callerを照合。cancel requestedと通信timeout(TaskCanceledException)、401/403(permission/quota)/429/5xx/404/409/410/412、unknown write outcome、cleanup、partial success、stable ID recoveryを合成HTTP+SQLiteで確認。実SDK retry条件・上限、Retry-After未取得の場合の扱いを明確化。安全保留・CAS/ETag・one-use approval・account bindingを弱めない。無条件リトライ、同じPOSTの重複、例外本文の露出禁止。

## I9-07 R-015 reminder diagnostics privacy（中）
Reminder diagnosticsの永続化/ログ/Debug/UI/共有export/backup経路を確認。合成予定タイトル・本文・token・path・email・CRLF sentinelで、秘密/予定内容が不要に永続化または共有されないかを実production formatter/SQLiteで確認。private local診断と共有用safe exportの契約を区別し、利用者が原因を判別できる固定分類/allowlistを優先。既存診断の無断全削除やデータ移行破壊は禁止。ACL/DPAPI/実機は別受入。

## 終了ゲート
- 全Core suite（基準479、増減理由/skip/exit code）、Windows Release cross-build/test compile、git diff --check。DB restore変更時はcrash probe Debug/Release、配布script変更時はPowerShell fixtureとFDD/SCD発行/hash確認。変更なしの場合は9G/9H証拠を再利用し今回未実行と明記。Windows runtimeを成功としない。
- docs/renewal/PHASE_9I_RESULTS.md、PROJECT_STATUS、ISSUE_REGISTER、AUDIT_COVERAGE_CURRENT、TEST_CLASSIFICATION、WINDOWS_ACCEPTANCEを整合更新。9Hの履歴は消さず新規指摘の根拠/状態を記録。台帳386件基準の変更数/重複を照合。独立レビューの未完了を維持。
- 後続Phase 9J候補: R-007/013 recurrence parity/性能、R-008/014 reminder候補展開・停止待ち・負荷、R-004 atomic writer 1k/10k/25k実測、検索性能再確認。R-011 Windows UIA/DPAPI/ACL、実OAuth/実機試験、全体独立レビューは残件として明示。今回のI9項目で未解決のものも残す。Cloud必須項目未完のままローカルhandoffしない。
- 個別commitは[skip ci]。renewal/developのみ非force push、remote HEAD/対象commitのpush workflow履歴確認。main/候補/指示書不変。日本語で根拠、変更、テスト結果、未確認、モデル実績の確認可否を報告しChatGPTレビュー待ちで停止。ローカル移行なし。
