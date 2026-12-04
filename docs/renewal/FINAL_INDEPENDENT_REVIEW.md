# Phase 9F 独立レビュー：未完了の作業記録

対象: renewal/develop `a1e2661f91ba3551c4b0131f587154ab8908320f`。指示書 `e745802fa3bbcf4794005b23ccde6f8b0c8cb66c`。開始時の作業ツリーはクリーンで、リモート対象ブランチは対象SHAと一致した。

## 進捗と制約

全体レビューは未完了。追跡382ファイルのうち、今回内容を確認したのは `.github/workflows/build-test.yml` の1ファイルのみで、残る381ファイルは独立レビュー未確認。ファイル分類別の照合、旧mainとの差分の機能別レビュー、呼出経路の検証、問題台帳の照合は未実施。旧main `ec1ebc34f290ef42844c4c852f7da2057bd3255a` との差分は187ファイル。従来の監査完了率を今回のレビューの根拠には使わない。

workflowはpush/pull_requestで起動する設定である。今回のコミットには `[skip ci]`、pushには `ci.skip` を使用する。

## 検証

- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test`: 終了コード0、469成功、失敗0、スキップ0。
- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build`: 終了コード0、警告0、エラー0。Windowsテストはコンパイルのみ。
- PowerShell fixture、FDD/SCD生成、公式脆弱性情報照合、Windows実行は今回未実施。実Google・実OAuth・実ユーザーデータは使用していない。

## 指摘と引継ぎ

不具合の検証は未着手であり、優先度別件数やP0/P1の不存在は判断できない。Cloud追加修正の要否も未判定。指定された独立レビューが未完了のため、その結果に基づくローカル引継ぎ可否は判断保留。

Superpowers `using-superpowers`、`requesting-code-review`、`verification-before-completion` を読み、証拠と未実施範囲の明示に適用。独立サブエージェントによるレビューは未実施。メインモデルはGPT-6.1 Terra、推論強度は確認できない。

## 継続調査（2026-12-04）

対象コードは引き続き `a1e2661`。その後の `acbc4e9` は本報告書のみの追加。開始時の作業ツリーはクリーンで、リモートは `acbc4e9` と一致した。今回、同期・認証、SQLite・バックアップ、配布をそれぞれ独立エージェントに割り当て、検索画面のページ状態・検索サービス・DB検索の一部を直接確認した。大規模ファイルの全体は確認しておらず、全ファイル監査は未完了。先の1/382に加え、部分確認したファイルは完了扱いにせず、完了率は1/382のままとする。

### 指摘候補（動作再現未実施）

- **R-001、P2相当、配布手順の互換性**：`README.md:158` はPowerShellのバージョンを指定せず `publish-release.ps1` の実行を案内する。`scripts/ReleaseLicenseMetadata.ps1:232` と `scripts/publish-release.ps1:179` は `[IO.Path]::GetRelativePath` を使用し、Windows PowerShell 5.1 の .NET Framework ではこのAPIがない。5.1で実行した場合に発行が失敗する懸念。PowerShell 7の明示と起動時のバージョン検査、または互換実装を推奨。Windows PowerShellでの実行による再現は未実施。Cloudでfixtureを用意して確認可能。一般利用者の配布手順確認に影響。
- **R-002、P2相当、条件付き配布障害**：`scripts/ReleaseLicenseMetadata.ps1:153-171,212-213` はNuGetの `license type="file"` で指定されたファイルを収集する一方、本文の存在をファイル名の `license` / `copying` 接頭辞で判断する。パッケージが他の合法な名前（例 `legal/terms.txt`）を指定し、他に該当する名前の文書がない場合、存在する指定ファイルを追加した後に「全文取得不可」として中断する。既存出力の保護を維持しつつ、検証済みの指定ファイル自体を本文として扱う修正を推奨。コード上の条件を確認したが実行再現と現行依存への該当は未確認。Cloud修正・合成fixtureによる検証が可能。

同期の固定OAuthユーザーキーについては `GoogleCalendarApi.cs:38-44` とJSONパス変更時の `MainViewModel.Settings.cs:122-176` を部分確認した。既存I-007と重複する懸念であり、SDKのトークン再利用と別client ID切替時の影響は未確認。新規の確定不具合には数えない。SQLite移行と復元の主要経路では事前検証、journal、rollback、transactionを部分確認したが、電源断・Windows ACL・別プロセス競合を含む安全性を保証するレビューではない。検索では範囲制限・検索ページ状態・打切り表示の接続を部分確認し、検索結果全体の正確性は未判定。

今回PowerShell、配布生成、追加テストは実施していない。前節の469件とビルドは前回の実測。指摘候補の再現と全範囲レビューを終えるまで、P0/P1の不存在、Cloud修正要否、引継ぎ可否は判定しない。

独立エージェント3件はGPT-6.1 Terra・lowを指定し、同期、データ保護、配布を担当した。再委任はない。独立エージェント報告はコードで一部照合し、未検証の事項を上記のとおり区別した。
