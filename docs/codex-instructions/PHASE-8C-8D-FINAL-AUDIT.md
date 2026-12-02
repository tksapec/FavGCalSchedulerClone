# Phase 8C～8D：残存コード監査の完遂と同期・データ整合性の閉鎖
COMMON.md、PHASE-8A-8B-CLOSURE.mdを参照し、本書を優先。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデルを確認できない場合は断定しない。Cloudで可能な実装・静的監査・合成試験・性能測定・クロスビルド・配布確認を全て完了後にローカルCodexへ引継ぐ。Windows固有実行は別受入ゲート。途中確認不要。

## 1. 基準と今回の完了目標
renewal/develop開始SHA a6922d354a955e843661d80d83a73c59312a3231、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md/remote/作業ツリーを確認、指示branchは参照専用。前回371 Core.Tests成功、Release cross-build警告/エラー0。基準282件中137監査完了/145部分調査/未調査0。IPC修正4d2240a、検索latest-request coordinator、ICS bounded readは実装済みで同じ作業を繰り返さない。
A=静的監査の残存145件と新規/変更版の閉鎖、B=同期安全性と保留解決、C=検索/一括操作の競合閉鎖、D=残るCloud品質ゲート。A/Bを主要工程にする。C/Dも独立sliceで継続。監査だけ、提案だけ、テスト件数だけを成果としない。各完結sliceは独立commit。時間制約時に未完を隠さず次回の具体的再開位置を記録。

## 2. A：Phase 8C 残存145ファイルの静的監査
- 現台帳の部分調査145件を開始時に分類し、全件の静的監査完了を目標とする。前回集計ではApp関連約97件、Tests44件、Coreに移動したsource1件、その他3件（実manifestで確認）。優先順は(1) DB・同期・復元・通知・終了・設定のサービスとViewModel、(2) UI操作/編集/一括/Undo/繰返しの残り、(3) 部分調査の全test source、(4) その他DTO/資料/script。各グループで監査完了まで進め、全グループを浅く読むだけで終えない。
- 基準282パスは維持。current tracked sourceの追加・移動・削除・変更をAUDIT_COVERAGE_DELTA.csvと突合し、現行sourceの網羅性を確認。baselineの完了数を現版全コード完了と混同しない。前回137完了のうち変更で影響した版も再監査。
- 個別の未完観点を読み、関数全体と呼出側/依存/保存契約を確認し、正常/異常/境界/並行/入力/資源/安全性/互換性/試験根拠を判断。テストはassertionを全読解し、behavior/source-only/Windows依存、fixture isolation、失敗を正しく検出できるか、空振りを確認。問題発見時は実際の再現、最小修正、回帰試験を優先。実読できていない箇所や契約未確認が残るファイルは部分調査のまま。静的レビュー完了と動作検証完了を別管理し、Windows runtime不足だけで静的レビューを未完にしない。Windows試験未実施は別の受入台帳に残す。
- 既存台帳の記録を活用して冗長な全件再調査/再文書化を避ける。根拠欄には対象版/関数/確認内容/関連test/未検証範囲を短く記録。未完残件をパスと残観点で特定。監査の件数を形式的に埋めない。
- 可能なら少なくともサービス/VM/UIの高リスク群を完了し、44部分調査testも閉鎖する。Aは他工程の未達を理由に停止しない。監査修正と証拠は独立commit。

## 3. B：Phase 8D 同期安全性を最優先で閉鎖
現GoogleCalendarSyncEngine.cs:1965付近 TryMergeTextConflictAsync は信頼snapshotがない/v1/ETag不一致/JSON不正時NotApplicable、2258付近 ExecuteSyncPlanAsync はNotApplicable後に従来executableItem.Actionへ進む。非テキスト同時変更の保留は信頼基準がある経路に限定されている。危険な全体上書きの可能性を再現テストで確認して修正。現LoadCreateReconciliationCandidateAsync(1028付近)はOutcomeUnknown単一操作のみ、RecoverUncertainCreatesBeforePullAsync(2923付近)はHeld/Orphanedで対象calendarの同期を保留。UIで解決できない保留を長期に残さない。
### B1 信頼基準なしの競合、field group mergeと明示解決（I-004）
- missing/v1/corrupt/stale snapshot、restore、binding/calendar/ID不一致、非対応のrecurrence/ToDo/reminder/time変更、delete-vs-editを分類。真の競合なのにNotApplicableからPreferLocal/PreferGoogleの全体上書きへ暗黙fallbackする場合、信頼できる基準がない理由を保持して保留・明示選択へ。正常な片側変更・ユーザーが既に明示選択した操作の挙動を壊さない。policyの意味を無断変更せず、previewと実行の分類を共通化し、無人同期での未確認操作を明示。
- 通常予定のfield groupを既存テキストmergeから日時（start/end/all-day/TZを原子的に扱う）、色へ拡張可能か確認。baseline/local/remoteで正規化した同一性、片側変更、両側同値、独立変更、真の競合を分離。remoteからcloneして変更するgroupだけを書き換え、Google固有属性を維持。recurrence、ToDo markerと通知の結合、削除・移動など安全性を証明できないものは保留。推測で値を補わない。
- 同期センターの競合詳細に利用可能なbase/local/remote、変更項目、選択の影響、信頼基準不明を表示し、明示的に解決可能な通常予定を本番操作へ接続。最新revision・binding・identity・ETag・baseline再読込、If-Match、remote response確認とatomic CAS commit。preview後変更は承認失効。remote成功/DB失敗、412、通信結果不明をdirty/intent/snapshotと整合させる。実SQLite+fake APIで通常sync/retry/preview/410/full/incrementalを検証。
### B2 保留された作成操作の安全な回復（I-002/005/007）
- 既存OutcomeUnknownのread-only preview→承認→再GET→CASを再利用。Heldのうち安定ID・marker・payload・同一account binding/canonical calendar/local identityを確実に証明できるケースを最初の拡張対象にする。CancelledBeforeRequest、別account、未送信、孤児、移動、削除、複数intent、payload相違は別分類で表示。404を未送信とみなさない。復元でbinding再承認が必要な状態を迂回しない。
- CalendarRepository.CompleteSyncCreateOperationAsync(1278付近)のoperation CASは現状InFlight/OutcomeUnknownのみ、duplicateMappingはoperation.LocalCalendarIdのみを照合している。安全なHeld遷移を追加する場合は明示承認に限定したtransaction契約、理由/状態/revision/identity/marker/ETagとalias/canonical calendar双方の重複mapping確認を含める。一般のHeld→Readyや自動再POSTは許可しない。operationの送信時revisionからlocalが変化していればdirtyを維持。削除・移動中のmappingの扱いをテスト。確定前の最新設定bindingも保証する。
- 同期センターの未確定operation一覧をdirty行だけに依存させず、孤児/複数/保留原因を表示し、安定ID再照合・明示放棄を安全に行える範囲で実装。放棄は履歴保持/remote無変更/再登録禁止の契約と明確な影響表示。保留中でも無関係な正常calendarを同期。対象calendar内のtoken進行と未確定intent保護を両立できない場合は安全な保留を維持し理由を明示。
- recurrence splitの新master→移動例外→旧master依存、途中失敗/再起動/undo/重複、CSV/paste/restore等全create入口のintent契約を重点監査し、不足テストと再現可能な不具合を修正。実Google API/OAuthは使用しない。固定token key/primary IDの限界は明記し、追加scopeや複数account方式を勝手に導入しない。
B1/B2独立commit。少なくとも信頼基準なしの危険fallback対策と、既存Heldに対する安全な利用者解決の実装を優先。全状態対応が困難な場合は具体的な未解決条件を記録。

## 4. C：検索と一括操作の最終整合性
- 前回EventListDialogのConfirmSelectionStillCurrentAsync(552付近)はpage snapshot再検索と選択ID存在を検査してからBulkEditAsync/BulkDeleteAsyncにIDを渡す。承認時点のsnapshot/行revisionを捕捉しているか（bulk編集dialog前後でpage stateを取得する時点）、preflightから実書込みまでのTOCTOUを確認。画面の検索世代だけでなくrepository transaction内CASで選択ID/revision/calendar/series identity等を検証し、他の同期・編集が割り込んだら全件を安全に中断/再確認する。既存のbulk atomicity/undo/生成occurrence/系列scopeを維持。同期によるrevision非変更の更新も考慮し、適切な比較を採用。承認後の変更を消さない。実SQLiteとbarrierによる決定的race、選択内容変更、soft delete、移動、restore、失敗/rollbackのテスト。
- 通常予定SQL pageを維持し、COUNT+fingerprintの全走査を同じscanにまとめられるか計測。snapshot検証を削って高速化しない。QuickSearchのdata paging、recurrence fallbackの同一検索世代の有界再利用を独立小sliceとして本番へ接続可能な範囲で実装。初回/次page/全件を同一fixtureで比較し、前回と取得量が異なる比較を全件速度改善と称さない。日本語/recurrence/exception/date/TZ/filter/ordinal ID/50,000 budget、cancel/reader解放/restoreを維持。FTS無理に採用しない。
- LatestSearchRequestCoordinatorのcancel callback例外、CTS Disposeとの競合、世代publication、close後の副作用を確認。純Core testと実SQLiteで確認。既存UIの完了表示/部分結果/ページ選択の契約を維持。Windows実画面確認は別。
C独立commit。

## 5. D：Cloudで残る受入と配布
- 現ISSUE_REGISTER全件を現コード・試験に照合。A/B/Cで優先修正した項目以外も「Cloud実装未完」「Cloud試験未実施」「Windows専用」「仕様制約/明示保留」「解決済み」を分けて管理。既存issueを単にWindows受入へ移さない。
- I-017 DB/WAL/SHM swap fault injection、I-024 通知durability/restore/異版、I-023 shutdown全task owner/timeout、I-025 MonthEventLayer keyboard/AutomationPeer、I-018 DST選択、I-019 CSV取込前preview、I-008 診断export最小化、I-026 backup暗号化の安全性判断等は監査と合わせ、実際の不足を安全に実装できる小sliceから閉鎖。Windows専用動作未確認を明示し、popup+DBのexactly-once保証を目標にしない。独自暗号方式や無断のDB暗号化禁止。
- PowerShellと新manifest/hash付きFDD/SCD publishは長期未検証。公式pwsh一時導入可否を一度実際に確認し、可能なら隔離環境でparse/実行/故障試験。不可なら具体的制約と代替dotnet publish/manifest/hash verificationを記録。依存台帳7project/前回CLI6projectの差を確認し未照合分のみ必要な公式情報で確認。無関係な依存更新なし。Actions tag固定は公式commitを確認できる場合のみ。Actionsは起動しない。
- 最新PROJECT_STATUS、AUDIT_COVERAGE/DELTA、ISSUE_REGISTER、TEST_AUDIT等を整合させる。各slice対象試験、最終Linux全Core suite（371件基準）、Release solution Windows cross-build、git diff --check、必要な合成SQLite/fake API/IPC/restore/fault/publish、Windows test compile、独立差分レビュー。Windows実行、実Google API、OAuth、実ユーザーデータ、Actionsは禁止。main変更、PR merge、release禁止。独立commit [skip ci]、可能ならci.skip付きPush、remote SHA確認。
- 最終報告：A～Dの完了/未完、監査の基準282件と現行追加版を別集計、今回実際に修正した問題と再現/試験、同期保留解決範囲、検索競合・性能、配布検証、全test/build、具体的Cloud残件（ファイル/関数/合格条件）、Windows専用受入、commit/Push。Cloud残作業がある限りローカルCodexへ移行しない。今回の全静的監査目標が未達なら次回は残りの監査を集中バッチで閉じる。