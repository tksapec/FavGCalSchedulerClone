# Phase 0A 状況

最新main `ec1ebc34f290ef42844c4c852f7da2057bd3255a` を基準に `renewal/develop` を作成。作業treeは `/workspace/FavGCalSchedulerClone-renewal`。前回の `work` (`a1267308fb18595e1132743aa77ef12d37645e47`) と未コミット `docs/renewal` は原状維持。旧監査とのコード差分14ファイルを確認し、影響のある同期サービス差分（syncTokenなし410を無条件リトライしない、競合skip時syncTokenを進めない）等を踏まえて旧所見を引き継ぐ。詳細 `REVISION_DIFF.md`。

Cloudの永続性は未確認。SDK 9.0.318を維持し、10.0.101をユーザー領域へ追加。クロスビルド成功、テストは.NET9 runtime/Windows Desktop不足で未起動。脆弱性CLIは再現可能な内部例外で判定不可。詳細 `CLOUD_ENVIRONMENT.md`, `BASELINE.md`。

テスト128ファイルは暫定ヒューリスティック分類（A/B候補73、D混在41、B/C 9、C/E 5）。メソッド単位の分類はPhase 0I。推奨するプラットフォーム非依存化案は`PLATFORM_INDEPENDENCE.md`。監査対象最新一覧は`AUDIT_COVERAGE.csv`、問題台帳は`ISSUE_REGISTER.csv`。

本Phaseの文書とスクリプトのみコミット予定。PRマージ、Actions起動、次Phaseは未実施。
