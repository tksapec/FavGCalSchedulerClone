# Phase 10C — Phase 10B中断成果の保全・Windowsテスト失敗解消（一括指示）

## 目的・制約
Phase 10Bは物理EscapeキーによるComputer Use停止で中断された。今回ユーザーが本指示を新しい作業として与えた場合、許可されるのは非GUIのローカル調査、コード修正、合成自動テスト、ビルド、配布整合性検証、記録、Git作業である。Computer Use、デスクトップ操作、UIAによる画面操作、ブラウザOAuth等、停止された操作を別ツールで迂回して再開しない。実際のGUI操作の再開は別途明示承認を待つ。WPF/STA等の自動テストはテストプロセス内の合成処理に限定し、既存デスクトップアプリに入力を送らない。操作停止が再度指示された場合は直ちに従う。
- repository tksapec/FavGCalSchedulerClone、renewal/develop。リモート基準SHA 144173e9626957d77731919adb8234a4451de19b を確認済み。Phase 10Bの変更はローカルworktreeに未コミットと報告されている。GitHubには存在しない。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 b8a56a02505efeaa06d9dd1b16f841e073eff803、指示書branchは参照専用。
- COMMON.md、AGENTS.md等、PHASE-10-WINDOWS-ACCEPTANCE-AND-LOCAL-HANDOFF.md、PHASE-10A-WINDOWS-ENVIRONMENT-AND-RESUME.md、PHASE-10B-SAME-ACCOUNT-WINDOWS-ACCEPTANCE.md、docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、各台帳を参照。現在のWindowsアカウント、既存SDK/worktreeを使用。別Windowsアカウント、VM、Sandboxの新設を求めない。合成一時rootと通常版の論理分離は維持。
- GPT-6 Luna・低（軽）原則、必要時のみ中。サブエージェントも同制限、最新ユーザーの許可に従う。他/上位モデルは明示許可時のみ。Superpowersの実体を確認し、systematic-debugging、TDD、requesting/receiving-code-review、verification-before-completion等を適用。利用不可/実効モデル確認不能は明記。
- 実Google API/OAuth、実token/client_secret、実DB/設定を今回使用しない。読み取り専用OAuthでも実アカウントの情報にアクセスするため、過去の許可を再利用して接続を再開しない。実OAuthは後日の別明示承認。通常アプリを停止・起動・操作しない。既存データの移動/上書き/削除、ACL/OS設定変更、force push/reset/clean、依存/TFM/schema無断変更、main/候補/指示書変更、PR/merge、Actions、公開/署名/releaseは禁止。全commit [skip ci]、push前workflow条件確認。

## C0 — 中断成果の保全・再開位置
1. 前回と同一のworktreeを特定し、git status --short、HEAD、branch、diff/stat（staged/unstaged）、untracked一覧、remoteを確認。新規checkout/reset/stashで既存成果を置換しない。Phase 10Bの変更をすべて保全。必要ならアクセス制限されたローカル領域に変更の安全な退避（秘密や実データの複製・共有禁止）。ユーザー由来の別変更とCodex変更を区別し、勝手に取り込まない。
2. 停止時TRX、ログ、SDK、FDD/SCD発行SHAまたはworking-tree diff、テストroot、テストプロセスの証跡を確認。報告値 Core 554/554、Windows対象tests 999/1030、31 fail/0 skipは中断時の実績で、今回の最終実績ではない。31件の正確なtest名、例外型、失敗assertion、fixture、再現条件、製品コード経路を安全な記録へ整理。GUI操作を伴うものは別承認待ち。
3. 残存processは読み取り専用の確認で、PID、起動元exeの絶対パス、引数、開始時刻、セッション、受入専用root/namespaceを照合。プロセス名だけで判断しない。既存通常版や不明なprocessには触れない。明確に今回のテスト用processと確認できる場合のみ、ユーザー許可範囲内で非GUIの安全な通常終了手段が利用できるか検討。強制killや別のGUIツールでEscape停止を迂回しない。安全に終了できなければ残存状態を報告し、そのprocess/rootを再利用しない。新規fixture rootを使う。実AppDataや通常tokenへのアクセスは行わない。

## C1 — 未コミットの安全性・受入モード差分レビュー（優先高）
- Phase 10Bの全変更ファイルとcallsiteを実際に読み、通常起動のAppPaths/DB/token/logger/backup/holiday/placement、single instance mutex/pipe、DI、startup/shutdown、Google client/scopeの既存動作を維持しているか確認。受入モードの明示opt-in、危険path拒否、通常path fallbackなし、IPCの分離、test root内に全書込を限定、実ユーザー設定を読まないこと。alias/junction/symlinkや初期化順も確認。安全性が立証できないテストは先行実行禁止。
- 受入OAuth read-only scopeおよび書込遮断の変更を精査。通常製品のscope、認証方式、token保存場所/DPAPI、予定・ToDo同期を意図せず変更しない。受入モードでの実OAuth/実Google readも本Phaseでは実施禁止。合成fake/拒否ゲートで実ネットワーク到達を防ぐ。OAuth認証やrefresh/revoke、settings dialog、起動自動同期、list/instance/metadata、insert/update/delete/move/batch等の全入口を照合。read-only scopeに頼るだけでなくwrite呼出そのものを拒否することをfakeで検証。実資格情報を取得・表示・ログ・コミットしない。不要なscope拡張・通常modeへの新しい制約導入禁止。
- DI登録漏れ、UI Automation provider未生成時クラッシュの既存修正をレビュー。実原因、発生順序、null/破棄済みpeer、dispatcher/lifetime、フォーカス・選択・アクセシビリティへの影響を確認し、回帰テストが問題経路を通ることを確認。例外握り潰しやUIA全無効化で回避しない。
- テスト専用の合成root分離を最小限に保つ。追加変更は再現/反証を根拠にする。通常版への機能追加/全面再設計はしない。新規コードと変更範囲を独立レビューし、確認した差分・SHA・指摘を記録。

## C2 — 31件の失敗調査・収束
失敗を一律テスト不備と決めつけない。TRXから個別ID/名称、分類、再現可否、根本原因、製品/テストの修正、対象再試験、未解決理由を表へ記録。関連原因でグループ化し、内部sliceで実施。全件について判定を残す。
- 最優先: SQLite lease cleanup競合、restore journal/DB/WAL/SHM/handle lifetime、二重dispose、stale lease、cleanup順、mutex/file sharing/session、parallel tests、temp root再利用。合成fixtureのDBのみで決定的barrier、別process crash/cleanup、Debug/Releaseの同一assemblyを検証。cleanup失敗や本番データに影響する修正を安易に隠さない。排他制御を弱めて通過させない。
- 次点: Google同期fixture期待値。既存契約（stable ID/ETag/CAS/one-use approval、binding、cancel/timeout、OutcomeUnknown、post-commit結果保護）と実コード・fake HTTPを照合。通常modeと受入modeを区別。期待値の変更は既存仕様と正しい製品結果が証明できる場合だけ。実API接続禁止。
- source assertions: 旧構造と現実装の差を確認し、意図した契約を維持するassertionまたはproduction behavior testへ修正。実欠陥を検知するassertionを弱めない。source-onlyを実GUI合格とみなさない。
- 時間依存/flake: clock、culture/timezone、固定sleep、scheduler、test parallelism、shared stateを調査し、deterministic clock/TCS/barrier・適切なisolationを利用。安易なsleep延長、retryでの失敗隠蔽、skip/削除/無条件pass禁止。fixture cleanupを本番保全と両立。
- その他の31件全てを漏れなく検討。先行する重要リスクを解消後、同一原因の対象testを繰返し実行して安定性を確認。未再現なら実行条件/証拠を残し、修正済みと偽らない。

## C3 — 最終非GUI検証・配布
- 既存SDK 10.0.404をプロセス限定PATH/DOTNET_ROOTで使用。最新修正コードのWindows Release restore/build、Core full suite、Windows-targeted full suiteを安全ゲート確認後に実行。project別TRX、件数/pass/fail/skip、exit code、実行SHAと差分、OS/runtimeを記録。基準Core 554、Windows 1030（新規/修正テスト増減は理由を明示）。CLIテストとGUI操作を区別。restore crash probe Debug/Release、合成DPAPI/ACL/IPC試験のうち非GUIで安全に実施可能なものを実行。別ユーザーDPAPI拒否やGUI-only操作など不可な項目は未実施。
- NU1510警告2件の具体的package/projectと理由を報告。依存削除は別判断。製品変更後は最終コードからFDD/SCDを別隔離出力で生成、PowerShell fixture、manifest・全hash・license/runtime、実データ混入なしを検証。cad4aefのI-060回帰も確認。既存publishを上書きしない。FDD/SCDの起動/画面操作を再開しない。前回の受入モード起動証拠は中断時コードに対する記録として保持。
- 実施できる自動検証を連続して進める。重大な安全問題がある箇所のみ停止し他の安全な作業を続行。利用枠等の制約時も成果を保全し、確実な再開点を記録。全test passを目標とし、fail/skipが残れば理由を具体的に記録。未実施を成功件数に加えない。

## C4 — 管理資料・Git・停止
- docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md にPhase 10Bの中断記録とPhase 10C結果を追記し、WINDOWS_ACCEPTANCE.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csvを必要範囲更新。31件個別判定の台帳（安全な情報のみ）を作成。テスト結果、独立レビュー範囲、通常/受入mode安全性、製品/配布/文書SHA、残存process、NU1510、GUI/実OAuth未実施を明記。
- 未コミット成果の全diffを確認し、レビュー・秘密混入検査・検証証拠を付け、適切なsliceでcommit [skip ci]。失敗が残る場合も明確に未完了として検証済み範囲/変更と再開点を保全。ユーザーの無関係な変更や秘密、実DB、生成物、TRX生データはcommitしない。renewal/developのみ非force push。remoteの進行を確認し、他branch不変、Actions push履歴、worktree状態を確認。無断merge/reset禁止。
- GUI操作と実OAuthは今回の自動作業の終了条件ではなく、別承認待ちの残項目。Computer Use停止を尊重し、再開許可を求める場合も非GUI作業を先に完了する。全工程が完了しても実運用/通常profile起動/main反映/実Google接続は行わない。ChatGPTレビュー待ちで停止。
