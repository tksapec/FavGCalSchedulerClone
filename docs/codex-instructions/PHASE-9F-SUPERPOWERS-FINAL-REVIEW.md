# Phase 9F：SuperpowersによるCloud最終独立レビュー
## 1. 作業目的・モデル・権限
ローカルCodexへの引継ぎ前に、刷新版全体の最終独立レビューを行う。ユーザーの今回の明示指定は GPT-6.2 Terra・軽（6.2 Terra light）。COMMON.mdのGPT-6 Luna原則より今回指定を優先し、上位モデルや思考強度への無断変更を禁止。実行環境でモデルを切替・確認できない場合はユーザー設定を尊重し、実モデル/強度の確認可否を正直に報告する。
Superpowersプラグインを必ず活用する。開始時に実際に利用可能なSuperpowersのスキル一覧・指示を確認し、レビュー計画、体系的なコードレビュー、原因調査、検証、完了前確認に適用可能なスキルを使用。スキル名は実環境で確認し、存在を推測しない。レビュー担当は既存実装の意図を鵜呑みにせず独立した立場で検証。独立レビュースキル/サブエージェントが利用可能なら、モデル・強度の指定を遵守できる範囲で活用。利用できない場合は理由を記録し別視点で自己レビューする。Superpowers自体が利用不能なら未使用を明記し、可能なレビューを継続するがSuperpowers使用済みとしない。勝手にプラグインを導入・更新しない。
今回はレビュー専用。製品コード、テストコード、設定、依存関係、既存仕様の変更は行わない。発見した問題は再現・根拠・修正方針・優先度を報告し、修正は次回承認後。必要な再現用合成fixture/スクリプトは隔離一時領域のみ。新規機能追加、リファクタリング、任意性能改善、ローカル移行を行わない。

## 2. 基準
repository tksapec/FavGCalSchedulerClone、対象 renewal/develop、レビュー開始SHA a1e2661f91ba3551c4b0131f587154ab8908320f、比較元main ec1ebc34f290ef42844c4c852f7da2057bd3255a。COMMON.md、PHASE-9E-HANDOFF-CHECK.md、PHASE-10A-10B-WINDOWS-ACCEPTANCE.mdは参照資料。本書優先。AGENTS.md等の適用指示、remote、HEAD、branch、作業ツリーを確認。instructionsは参照のみ。HEADが想定と異なる場合は理由と現行差分を確認し、無断で古い版に戻さない。既存差分保全、force/reset/clean/branch削除禁止。
Phase 9Eの既報：381/381静的監査完了（追跡382、台帳自身は自己参照除外）、Core469 pass/0 fail/0 skip、Windows cross-build 0 warning/error、PowerShell fixture、FDD65 payload/66 checksum、SCD522/523、依存18 UNKNOWN0、Cloud必須未完了0。ただしこれらは前回の記録であり、新レビューで確認する根拠であって合格を保証しない。

## 3. 全体を漏れなくレビュー
git ls-files と全現行ファイルを突合し、今回専用のレビュー対象一覧を作る。過去のAUDIT_COVERAGE_CURRENT.csvは参照するが、その完了マークを今回の独立レビューに転用しない。全ソース、テスト、XAML、設定、ビルド/配布スクリプト、依存、管理文書を対象とする。非コード素材は用途・整合性・由来・ライセンス等に応じ確認。巨大ファイルは責務・関数群単位に分割して実読し、呼出元・依存先・失敗経路を追う。差分だけ、grepだけ、テスト成功だけで全体レビュー完了としない。mainとの仕様・機能比較も行い、意図的変更と回帰を区別する。実施範囲と未確認ファイル/関数を記録する。
重点領域：
- アーキテクチャ・DI・層間責務、ライフタイム、非同期所有、初期化・起動終了・自動同期、二重起動/IPC、タスクトレイ。例外、キャンセル、再入、deadlock、Dispose、shutdown timeout、dispatcher/UI thread。
- SQLite schema/migration/transaction/CAS、全保存入口、stable ID/outbox/intent/baseline、dirty/ETag、Google Calendar pull/push、初回binding、account/calendar不一致、duplicate/alias、preview one-use承認、create response loss/503 retry/409/404/410/412、同期token更新、部分失敗、例外・繰返し分割・再開、復元後の再同期、安全保留・明示復旧。全経路で誤上書き・誤削除・重複・データ消失を重点確認。SDK合成HTTPと実OAuthを区別。
- 予定/ToDo/タグ/休日/色/通知/コピー貼付/Undo/一括操作/編集/削除、時刻/TZ/DST/終日/繰返し/RRULE/RDATE/EXDATE/EXRULE、外部Googleデータ互換、計算と境界条件。旧mainの機能喪失や操作契約変更を確認。
- 検索（詳細/QuickSearch/日本語/文化/期間/ページ/安定順/結果snapshot/取消）、繰返し展開・例外・高密度表示、10,000 display/50,000 search budget、部分表示の明示、性能・割当量・無制限資源消費。安全なcache契約なしで最適化を要求しない。
- WPF/XAML binding、command state、選択、focus、キーボード/UIA、DPI/IME/high contrast、dialog、再描画、状態通知、使いやすさ、一貫性、エラー表示。Cloud静的/コンパイル確認とWindows実画面検証を区別。
- 通知のclaim/attempt/delivery/snooze/history原子性、DB失敗、再起動、fallback、restoreとの競合、shutdown、重複抑止。exactly-onceを保証しない。バックアップ/復元/ZIP/DB/WAL/SHM/永続recovery journal、障害・取消・中断・rollback failure、手動回復、世代保全と起動拒否。
- セキュリティ・プライバシー：現行client_secret.json方式、OAuth broker/scopes/DPAPI CurrentUser/token path/single-account前提を維持。credential/予定情報の漏えい、診断/ログ/CSV、入力制限、パス/ZIP traversal、外部ファイル、権限、依存と供給網、実ユーザーデータの保護。任意暗号化や複数アカウントなど仕様判断を不具合と混同しない。
- .NET10、全project/solution/global.json、NuGet/runtime/native、FDD/SCD、PowerShell、manifest/checksum、apphost/ライセンス/帰属・notice、旧出力保護、再現性。アプリ自身のLICENSEは権利者判断、公開/署名しない。過去の脆弱性照合を現在の安全保証としない。公式advisoryを取得できる範囲で実バージョンと照合し取得日時・未確認範囲を明記。
- テストの質：実際の本番経路、fixture隔離、assertionの妥当性、正常/異常/境界/競合/取消、偽陽性、source-onlyと動作試験の区別、時間依存、後片付け、重複test、未検証経路。管理資料と実装の矛盾、Windows受入手順の不足を確認。

## 4. 検証と報告
レビュー指示に含むCloud検証は許可範囲。既存のsetup/scriptを使用し、全Linux Core.Tests（469基準）、Release Windows cross-build、Windows test compile、PowerShell license fixture、隔離FDD/SCD publishとmanifest/hash、git diff --checkを可能な範囲で実施。再現に必要な追加合成testは一時領域のみ。実Google/OAuth/実ユーザーDBなし。Windows専用testやUI実行は未実施とする。新たな大規模基盤や無関係なbenchmarkを追加しない。環境不足・取得不能は具体的な試行と制約を報告。安全性に関係する問題は最小の再現で裏付け、仮説と確認済みを明確に区別。
成果は docs/renewal/FINAL_INDEPENDENT_REVIEW.md と必要なら今回専用の REVIEW_COVERAGE_FINAL.csv のみを renewal/develop に保存。既存監査台帳やISSUE_REGISTERの完了状態を勝手に書き換えない。今回専用レビュー台帳には対象path、確認範囲、完了/部分/未実施、根拠、関連findingを記録。自己参照除外ルール明記。既存のユーザー変更に干渉しない。各指摘は ID、重大度（Critical/High/Medium/Low）、確度、path/行/関数、発生条件、現象、原因、影響、再現証拠、最小修正案、検証方法、Cloud修正要否を記録。確証のない問題は要確認、意図的制約・任意改善・Windows受入項目は別分類。指摘なしでも根拠と未確認範囲を記録。
最後に全領域の再確認（Superpowersの実利用可能な検証・レビュー手順）、対象一覧と実読範囲の突合、結果と根拠の整合、変更差分を確認。Cloudで直すべき実質不具合があるかを判断し、引継ぎ可/条件付き可/不可を明示。Critical/Highを未解決のまま合格としない。実Windows・実Google・権利者判断は別受入。既存Cloud完了判定を盲信しないが、任意追加仕様で終了条件を際限なく拡大しない。
レビュー報告書のみcommit [skip ci]、可能ならci.skip Push、remote SHA一致と作業ツリー確認。main変更、指示branch merge、実装変更、GitHub Actions、PR merge、release、署名、公開は禁止。実モデル/強度・Superpowersで使用した実スキル/独立レビュー実施状況、全対象分母と実完了/部分/未実施、テスト実数、重要指摘、引継ぎ判定を日本語で報告。途中確認不要。レビュー完了後は停止し、修正やローカル移行は次のユーザー指示を待つ。