# Phase 9F：ローカル移行直前の独立・全体最終レビュー（Superpowers）

## 1. 目的と対象
Phase 9EでCloud必須開発を完了したが、ユーザーの明示指示により、ローカルへ引き継ぐ前に現行の全体を改めて独立レビューする。実装の追加・刷新ではなく、これまでの実装・監査・試験・完了判定に見落としがないかを検証する工程とする。過去の監査台帳100%やテスト成功を安全性の証明とみなさない。
対象repository: tksapec/FavGCalSchedulerClone
対象branch: renewal/develop
対象開始SHA: a1e2661f91ba3551c4b0131f587154ab8908320f
旧版比較基準main: ec1ebc34f290ef42844c4c852f7da2057bd3255a
COMMON.md、PHASE-9E-HANDOFF-CHECK.md、PHASE-10A-10B-WINDOWS-ACCEPTANCE.mdを参照。本書を今回優先。instructionsは参照専用、マージ禁止。開始時にremote/branch/HEAD/worktree/適用AGENTS.mdを確認し、想定外の先行変更を保護。指定SHAとremoteが異なれば差分を調査しレビュー対象を明示する。破壊的操作禁止。
基準実績: 381/381静的監査完了（追跡382、台帳自身除外）、Core.Tests 469 pass/0 fail/0 skip、Windows Release cross-build 0警告/0エラー、PowerShell fixture、FDD/SCD本番script成功、18 NuGet依存UNKNOWN0、FDD 66/SCD 523 checksum全一致、ISSUE_REGISTER区分2は0。これらは前回実績であり今回の実行結果ではない。Windows実行/実Google/実ユーザー移行は未検証。

## 2. モデルとSuperpowers（今回必須）
- ユーザー指定の GPT-6.2 Terra・軽 を使用する。今回だけCOMMON.mdの通常モデル指定より優先する。中・重・その他のモデルへ無断変更しない。サブエージェントを使用する場合も同等の制限を守る。モデル/推論強度が実行環境から確認できなければその事実を報告し、確認済みと断定しない。
- Superpowersプラグインを実際に使用する。開始時に利用可能なプラグインとスキルの一覧・各手順を確認し、コードレビュー、作業計画、体系的なデバッグ、検証、独立レビューに適用できるスキルを選び、その実際の手順に従う。存在を確認していないスキル名を捏造しない。利用可能な場合は指摘の独立検証にも活用する。使用したスキル名と適用内容を記録。
- プラグインが利用不可、または一部手順がCloud制約により実行不可なら、障害を具体的に記録し、同等の独立レビュー手順で可能な範囲を進める。勝手なインストール・設定変更・別モデルへの変更をしない。利用できなかった機能を使用済みと報告しない。
- 初めにレビュー計画を作り、責務単位に分割する。各グループは実際のソースと呼出側・テストを読み、指摘を追跡可能な証拠で裏付ける。過去の台帳は索引・参照資料として再利用してよいが、レビューそのものの代替にしない。可能なら最初の指摘と独立した再確認を行う。

## 3. 全体レビューの範囲（省略不可）
git ls-filesを基に追跡ファイルの実一覧を作り、製品ソース、XAML、テスト、ビルド・配布script、依存/設定、ドキュメントを漏れなく分類する。生成物・バイナリは内容と役割に応じた確認方法を使う。各対象について実ファイルを確認し、レビュー済み/未確認/対象外と理由を記録。監査済みの表示だけを根拠に完了にしない。大ファイルは関数・責務単位に分け、全体を確認。mainとrenewal/developの変更を機能単位で比較し、旧版機能の欠落や意図しない仕様変更も確認する。

### A. アーキテクチャ・実装品質
Core/Application/Infrastructure/Appの依存方向、責務分離、DI lifetime、public API/Compile Link、例外・取消・非同期/Dispatcher、メモリ・DB/HTTP handle・timer・event購読・dispose、並行処理、deadlock/race、異常時の終了、安全な境界。過度な設計変更を前提にせず具体的不具合を探す。

### B. Google Calendar同期・認証（最重要）
local-first、全create入口とatomic intent、stable ID/marker、POST結果不明/同一ID SDK retry、401/403/429/5xx/timeout/409/410/412、If-Match、pull/push、同期token/pagination、CAS、競合承認のone-use/対象revision/ETag/binding/policy、再試行・再起動・復元、recurrence split中断、移動・削除・Undo・同時編集、孤児/複数intent/重複mapping、誤紐付け・silent overwrite・意図しない再作成、正常calendar継続、診断の正確性。合成HTTP試験での503最大3回は実Google全条件の保証ではない。fresh Repository testはOS再起動試験と区別。既存の安全保留と真の欠陥を区別。
現行client_secretファイル、GoogleWebAuthorizationBroker、既存Calendar scopes、DPAPI CurrentUser、既存AppData/token path、single-account前提の互換性。固定token keyとprimary ID guardの制約を把握。実Google/OAuth/実資格情報は使用しない。

### C. DB・データ保護・移行
SQLite schema/migration/transaction/CAS/locking/WAL/SHM、revision、snapshot/outbox、バックアップ/restore journal、swap/rollback/cleanup/再起動fail-closed、通知台帳の復元・破損・世代混在、旧版DBと設定の移行互換、データ消失・誤初期化・誤上書き。CSV/ICS/legacy importの境界、encoding、入力制限、明示承認、悪意あるZIP・CSV formula、atomic保存と取消。現行の平文DB/ZIPの制約は明示し、無断暗号化や鍵管理変更を提案の実装にすり替えない。

### D. 予定・ToDo・日時・検索・性能
月/週/日/年、終日/複数日、例外/シリーズ編集、繰り返し分割、RDATE/EXDATE/EXRULE、DST重複/欠落、タイムゾーンと境界、タグ/休日/色、ToDo進捗・期限/完了、コピー/貼付、一括編集/削除、Undo、同期との整合。通常/繰り返し/QuickSearch/詳細検索、DB paging、snapshot/fingerprint、latest-wins/取消、検索条件・結果順序・範囲、50,000 search work/10,000 display work上限と警告、部分表示を通知・編集に誤適用しないか。前回性能改善の同一条件/結果一致の証拠も点検。安全性のないキャッシュや閾値の無断変更は不要。

### E. UI/UX・通知・Windows固有機能
XAML/binding/command/event/状態遷移、ダイアログ、keyboard/focus/UI Automation/AutomationPeer、DPI/IME/high contrast/複数monitor、誤操作防止、同期センター、ページボタンと選択状態、エラー/保留/部分表示の案内、起動・多重起動/IPC・tray・session ending・shutdown drain・強制終了、通知の配信・重複抑止・スヌーズ/再通知・履歴・音・復元競合。Windows専用の実動作はCloudでは未実施として、静的欠陥・Windowsで確認すべき仮説・合成試験で確定できる欠陥を区別。

### F. セキュリティ・配布・依存
秘密情報、OAuth/DPAPI、ログ/診断exportの個人情報、権限/ACLの前提、入力検証・パス・一時ファイル・外部通信・依存ライブラリ・サプライチェーン、GitHub Actions起動条件。実解決版と公式NuGet advisory記録、FDD/SCD実pack・runtime/nativeの評価範囲。必要な現時点の確認は公式情報を優先し、取得できなければ未確認とする。過去の照合結果から現在の脆弱性なしと断定しない。
publish-release.ps1/ReleaseLicenseMetadata.ps1、assets実解決、staging/旧出力保護、FDD/SCD apphost/runtime/license/NOTICE/copyrightの同梱、manifest/checksum、READMEと実操作の整合。アプリLICENSE未宣言は権利者判断、勝手に決定・公開しない。一般配布の法的適合を保証しない。

### G. テスト・管理資料・引継ぎの品質
Core/Windows両suite、実本番経路vs source-only assertion、正常/異常/境界/競合/故障注入、mock fidelity、flaky/time-dependent/fixture isolation、テスト自体の欠陥と未検証範囲、過去の結果の再現性。テスト件数だけで評価しない。ISSUE_REGISTER全36件、現行監査台帳、PROJECT_STATUS、WINDOWS_ACCEPTANCE等の完了条件と実コード/実試験を照合し、形式的な区分変更で未達を消していないか確認。ローカル受入手順が現実的で実ユーザーデータを隔離できるか、Windows固有確認や実Google別承認の不足がないかも点検。

## 4. 指摘の検証と実行制約
- 指摘は実コード・呼出経路・仕様・再現条件・影響・既存防御を照合し、可能な範囲で既存テストまたは隔離一時fixtureにより反証/再現する。単なる一般的ベストプラクティスや好みを不具合としない。発生条件が不明な懸念は仮説とする。
- 優先度P0(重大データ損失・重大セキュリティ等)/P1(重要な機能障害・移行阻害等)/P2(限定的な不具合・性能/品質)/P3(軽微な改善)を具体的影響で付ける。確認済み不具合、コード上の合理的懸念、環境制約、任意改善、既知仕様制約を分ける。過去に解決した問題の重複指摘を避ける。
- Cloudで実施可能な確認として、必要な環境構築後に既存の scripts/cloud-env.sh を用いてCore全suite（469基準）、Release Windows cross-build/Windows test compile、PowerShell fixture、必要なFDD/SCD本番script/hash/notice確認、git diff --checkを実行。再現性に疑問のある重要テストは対象再実行。過去成功を今回成功としない。実行不能なら試行・障害・未確認範囲を記録。実Windows runtime/WPF UI/DPAPI/ACL/実通知は別受入。合成のみ。
- 今回はレビューを目的とするため、製品コード・テストコード・依存・DB schema・設定・ビルドscriptの変更は行わない。再現に必要な補助コードは隔離一時領域に置き、既存テストを書き換えない。不具合の修正は次のユーザー判断に分け、指摘と推奨修正方針を示す。重大問題があれば即時に明記し、他の安全なレビューを続ける。自動修正・コミットへの紛れ込み禁止。
- 実ユーザーDB/token/client_secret/実Google API/OAuthなし。ローカルへの移行なし。main変更、PR merge、GitHub Actions起動、公開、署名、release、force push、破壊的reset/cleanup禁止。無断の外部サービス送信/資格情報保存なし。

## 5. 成果物・完了判定
開発branchに docs/renewal/FINAL_INDEPENDENT_REVIEW.md を作成し、実レビュー対象SHA、対象ファイル分類別件数・確認数・未確認数と具体path/理由、Superpowers使用実績、検証条件、指摘一覧、Windows専用残件、過去完了判定の妥当性、引継ぎ可否を記載。必要に応じて同ディレクトリに全対象のレビュー確認台帳を追加し、実際の各ファイル/確認範囲/根拠/残観点を追跡できるようにする。既存監査台帳を書き換えて未確認を隠さない。レビュー成果物自体は自己参照除外を明記。報告書の既存ファイルがある場合は無断上書きせず差分または別名で保存。
指摘ごとにID、優先度、path:line/関数、現象、再現条件、根拠、影響、推奨修正、確認状態、Cloud修正可否とローカル受入への影響を記載。P0/P1がなければないと明記するが、確認不能範囲も同時に明記。レビュー範囲が残れば全体レビュー完了としない。Cloud必須修正/再検証が必要ならローカル引継ぎを保留し、具体的な修正候補を列挙。Windowsでしか確認できない項目と任意の改善を引継ぎ阻害と混同しない。
レビュー記録だけをrenewal/developへ独立コミット [skip ci]、可能ならci.skip Push。製品ソース等に変更がないことを開始SHAとの差分で確認。remote SHA一致と作業ツリー状態を記録。GitHub Actionsの自動起動条件を事前確認し起動を避ける。
最終報告は日本語で、モデル/思考強度の確認可否、Superpowers実使用スキル、レビュー対象/網羅率、優先度別指摘数、特に重要な指摘、検証結果、変更なし/レビュー記録のみのcommit SHA、Cloud修正必要性とローカル移行可否を簡潔に示す。途中確認は安全な範囲で不要。ローカル作業には移行せずレビュー報告で停止する。