# Phase 3B残課題・3C本番統合（Cloud完遂方針）
COMMON.md、PHASE-3B-CLOSURE-3C-FOUNDATION.mdの安全契約を継承し、本書を優先。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。確認できないモデルは断定しない。
ユーザー方針：Cloudで実装・静的監査・合成動作試験・性能測定・クロスビルド・配布構成確認が可能な作業をすべて完了してからローカルCodexへ引き継ぐ。Windows固有の実行・WPF実画面・DPAPI・実Google APIは別のローカル受入ゲートとし、Cloudで可能な実装を止める理由としない。ただし実データ/実API/Actionsは許可なく使用しない。途中確認不要。

## 1. 基準
renewal/develop 開始SHA fd37f4e9eee10cec1d7d50879344dcfd851d287c、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時remote/作業ツリー/AGENTS.md確認、指示branch参照のみ。前回300 Core.Tests成功、Release cross-build警告/エラー0。基準282件（30完了/91部分/161未調査）。3B部分実装、3C純テキストmergeとCreate snapshot v2のみ。既存結果を再利用し、資料の再生成より実装優先。

## 2. A：3Bの残存状態・回復導線を完成
優先1：保留の解決。現RecoverUncertainCreatesBeforePullAsync（2372付近）はHeld/Orphanedで対象calendar全体を停止するが、利用者の解決導線が未完成。同期センターで対象local ID/実calendar/操作状態/理由/現在のremote照合結果を表示し、再照合・安全に確認可能な解決を提供する。アカウント/ID/marker/ETag/最新revisionを検証し、操作確定はCAS+transaction。確認なしの新ID再送、タイトル一致だけの紐付け、曖昧remote削除は禁止。結果不明404は自動未送信認定しない。明示的に操作を放棄する場合も、登録済みremoteの可能性と結果を表示し履歴を保持。判別不能な対象だけを安全に隔離できるか検討し、pullで別local rowを作る/未反映変更を飛ばしてtoken進行する危険があるならcalendar保留を維持。その場合も他calendarは継続、理由・再開操作を明示。無限再試行や診断の増殖を防ぐ。
優先2：状態遷移。CancelUnsentDeletedSyncCreateOperationAsyncはHeld+英語診断文字列を取消の識別に用い、回復preflightもその文字列で除外する。BackupService.PrepareRestoredSyncStateAsync（268付近）がHeldをOutcomeUnknownへ変換し診断を書換えるため、取消済み操作も結果不明扱いされ得る。取消済み/送信未確定/回復不能を構造化した状態またはreason codeで区別。restore前の取消が確実か、古いbackup時点以降の送信可能性も考慮し、自動再送・誤取消をしない。必要なら非破壊migration。Ready/claim/POST/成功確定、同時編集・削除・移動・undo、並行engine・同時回復、orphan、restoreを再現する。DeleteUnlinkedCreateAsync（1179付近）の最新remote ETag採用が競合方針を回避しないか確認し、ユーザーが削除を認めた版と不一致ならhold。旧IDなし削除済み行のMarkSynced経路も旧曖昧Createの消失につながらないか検証。
優先3：全作成入口を閉じる。前回のcreate call site調査を再利用。MainViewModel.Recurrence.cs:220～295のシリーズ分割はfuture masterにintentを付与済みだが例外移動・旧master短縮・旧例外削除との依存順序が残る。例外は通常Createではなく新master確定後に正しいoriginalStart/instance IDを解決して条件付き操作する。旧シリーズ短縮や旧例外削除を新シリーズ確定前に行うとデータ損失、新シリーズ作成だけ先行すると一時重複が起こり得る。段階状態/部分成功の再開を定義し、順序・障害・再起動・undo・DST/終日/移動済例外を試験。Google側複数操作を原子的と称さない。必要な最小永続依存記録を許可。通常例外に誤ってPOSTしない。未対応作成入口は実際の呼出しを確認し、既存仕様維持または明示保留/解決を整備。CSV/Paste/Importの既実装をやり直さない。
受入：実SQLite+fake API/SDKで残るrace matrixを確認。正常create→update→delete、復元、409、marker、404、412、token、旧データ、重複guardを維持。ユーザー解決は純.NETのuse caseを実動作テストし、WPF接続は静的レビューとcross-build。3BはCloudで検証可能な要件の達成とWindows実行未検証を区別し、未完なら具体的項目を残す。A独立commit。

## 3. B：3Cの正確なsnapshot・merge本番接続
Aの全残作業が一度に完了しなくても、通常の既存Google ID付きイベント（未確定Create/復元/孤児/重複/アカウント不一致を除外）の安全なmergeを独立sliceとして実装可。Create安全性を弱めない。この限定の並行実装は明示許可。I-004全体の完了とは区別。
- 現ThreeWayTextMergeはTitle/Location/DescriptionのOrdinal比較で競合項目を返すのみ。既存GoogleEventMapper、EventDirtyFieldTracker、AppSettings.SyncConflictPolicy、BuildSyncPlan（1663付近）、ApplyAppOwnedFields、MarkSynced/TryUpsertSyncedEventAsync、TodoReminderPolicy、手動discard/Retry/Pull/410/Previewの実契約を確認。
- clean pull・成功Update・手動解決時に実remoteフィールドとETag・account/canonical calendar/remote/local IDを同一transactionで保存。既存Create snapshot v2を再利用し、送信payload由来v1/復元後無効化snapshot/ETag不一致/壊れたJSONは信頼しない。local revision CASと基準snapshot更新を結合。local-only通知設定や同時編集を上書きしない。旧dirtyで基準なしは、remote ETag一致等で元の同期基準を正当に確定できる場合のみbootstrap。基準不明の競合を最新remoteや現在localで擬似的に解消しない。
- 通常予定の独立テキスト変更から本番統合。base/local/remoteを同じ正規化契約で比較。null/空文字、改行、日付/時刻・offset/TZ、色、Google管理属性、ToDo marker、通知、繰り返し等を監査し、複合グループを単純3項目に混ぜない。Title/DescriptionにToDo markerを含む場合は意味の整合を保ち、未対応なら保留。テキストだけでなく他フィールドも比較し、独立変更を全フィールドPUTで上書きしない。安全な変更項目のみを現在remoteに適用し、Google管理フィールドを保持。ETag If-Match必須。
- 予定単位のPreferLocal/PreferGoogle/SkipLocalDirtyを、独立変更を保持し真の競合項目にのみ優先方針を適用する設計へ段階移行。既存ユーザー選択の意味をUI説明・診断・テストと整合。真の競合は両方の値/基準/対象項目と安全な解決導線を保持。未対応の日時/recurrence/通知/削除対編集等の競合を自動全項目上書きへfallbackしない。一方、通常非競合更新・削除・ToDo等の既存機能を無条件停止させない。
- plan/preview/実行/retry/pullで同一判定を利用する。Previewは書込みなし。merged remoteの成功後はlocalにも独立したremote変更を反映し、実応答snapshotとETagを同時保存。通信中のlocal editはCASで保護し、remote成功後DB失敗は次回照合・保留で回復。412でtokenを進めない。410/restore/unsupported event type/identity不明を検証。
- 合格テスト：件名local変更＋場所Google変更の両方保持、同値、真の競合（各policy）、説明null/空、未変更remote属性/attendees/conference/extended properties保持、legacy dirty基準なし、ETag変更、snapshot stale/corrupt、同時local編集、remote成功後DB確定失敗、ToDo/日時/終日/recurrence/通知グループ、削除対編集、preview/retry/pull整合。実SQLite+fake API/SDK、純関数表形式テスト。既存300件の正常仕様を保ち、期待変更は仕様根拠を示す。B独立commit。
- 余力があれば上記安全契約で色・日時/終日/TZ・recurrence・通知の不可分グループへ拡張。全対応できなければ適用範囲と残課題を正確に報告し、無理な全面変更を行わない。I-004は実装/検証済み範囲を明記。

## 4. C：Cloud完遂に向けた監査・次段階の準備
実装と関連する基準ファイルの実読解をAUDIT_COVERAGE.csvへ反映。282パス維持、新規/変更版はDELTAへ。実際に監査した観点・残観点を記録し、未調査のApp/ViewModel/Service・テストを優先。資料だけで時間を使い切らない。A/Bの未達だけで無関係な安全な調査まで中止しない。
検索刷新の次工程に備え、既存SEARCH_PERFORMANCE_AUDIT.mdと現search codeの差分だけを確認し、現在の検索契約、テスト可能化の境界、FTS5日本語substring/trigram・短語・recurrence・cancelの実装再開点を簡潔に記録する。今回は検索本体の変更はしない。
Cloud側の実装・静的監査・合成試験を全て終えるまでローカルへ引継がない。Windows固有受入項目は別リストで累積管理し、WPFテスト未実行とCloudで修正可能な未完を混同しない。

## 5. 検証・保存
各slice関連テスト、最終Linux全suite、Release solution cross-build、git diff --check、migration/backup/rollback、既存Windows test compile、依存方向を確認。Windows runtime不足やNuGet CLI既知障害は不要な反復をしない。実Google API/OAuth/実ユーザーDB/Actions禁止。SDK/依存無関係更新、main変更、PR merge、release禁止。A/B独立commit、[skip ci]付き、可能ならci.skip付きPush、remote SHA確認。
作業制限なら成功sliceを保存して具体的な残関数/試験を報告。次回に同じ抽象指示を繰り返さないため、受入項目ごとに実装/合成検証/Windows未検証/未実装の区分を記録。
最終報告：3B/3C各完了可否、回復UIと状態遷移、分割例外・全入口、snapshotとmerge有効範囲、正常系と競合テスト、全件数/失敗/skip、build、監査増分、Cloudで残る課題とWindows専用課題、commit/Push。