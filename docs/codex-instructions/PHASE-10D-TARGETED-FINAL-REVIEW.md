# Phase 10D — Phase 10C差分の最終重点レビュー・回帰収束

## 対象・制約
- renewal/develop @ fb5115949897d6623a7b41f52a270b4363cba061、製品成果73183dc7a0509702eee56171f78be436c749898a。基準10A 144173e9626957d77731919adb8234a4451de19bから2コミット/53変更ファイル。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 b8a56a02505efeaa06d9dd1b16f841e073eff803、指示書branchは参照専用。
- COMMON.md、AGENTS.md等、Phase 10B/10C指示、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PHASE_10C_FAILURE_DISPOSITION.csv、WINDOWS_ACCEPTANCE.md、全台帳を読む。現在のWindowsアカウント・既存SDK/worktreeを継続。別Windowsアカウント/VM/Sandbox不要。非GUIのコード/合成テスト/ビルド/配布検証のみ。Computer Use、デスクトップ操作、UIA外部操作、FDD/SCD GUI起動、実OAuth/Google APIは別明示承認まで禁止。WPF/STA自動テストは合成fixture内に限定。通常版/既存アプリ/実DB/設定/実token/秘密に触れない。
- GPT-6 Luna・低（軽）原則、必要時のみ中、サブエージェント同制限・最新ユーザー許可に従う。他/上位モデルは明示許可時のみ。Superpowersの実体を確認しsystematic-debugging、TDD、requesting/receiving-code-review、verification-before-completionを適用。全体監査の繰返し不要。今回の確認事項に集中、D1〜D4を連続実施。
- git status/diff/remote確認、既存変更保全。指定branchへの非force push、全commit [skip ci]。Actions、main/候補/指示書変更、PR/merge、公開/署名/release、無断依存/TFM/schema変更、破壊的reset/clean禁止。実運用移行なし。

## D1 — 繰り返しシリーズ移動の意味的回帰（最優先）
ChatGPTが73183dcの MainViewModel.Recurrence.cs SaveEntireSeriesAsync、CalendarRepository.LoadSeriesEventsAsync、RecurrenceExpansionService、CalendarMoveUndoRegressionTests の現行コードから確認した点:
1. SaveEntireSeriesAsyncは別calendar移動で全IsRecurrenceExceptionを新IDのstandaloneへ変換し、IsDeleted=falseを無条件代入する。LoadSeriesEventsAsyncのSQLはis_deletedをfilterしない。削除済み例外（cancelled occurrence）が移動先で復活する具体的経路。合成RRULE COUNT=3＋削除例外を再現し、削除済み発生を移動先に作成しない・復活しないことを検証。
2. 同メソッドは移動先masterのRecurrenceJsonを保持してstandalone化した例外のOriginalStart/parentを消す。例外で置換されるはずの元発生が移動先masterから生成され、変更済み例外と重複する可能性。現行回帰testはリモートevent resource数2件とstandalone属性を確認するのみで、実際の展開結果を検証していない。RRULE COUNT=3＋2日目時間変更例外で移動前/後の展開件数・日時・題名・通知/検索の意味が等価か、ローカルとfake remoteの両方で再現。削除例外は元発生を抑止する必要がある。全件の単純standalone化を正解としない。
3. LoadSeriesEventsAsyncはlocal parentまたはremote recurring IDのORで検索し、calendar条件なし。異なるcalendarで同じremote master IDの例外が混入する可能性。明示calendar境界、local/remote parent identity、異なるaccount/calendarの衝突、移動前/後のtombstone世代を検証。既存他callsiteも必要範囲調査。
4. 旧シリーズを先に削除して移動先作成が失敗/OutcomeUnknownの場合、予定が失われる危険を既存sync planの順序・intent・回復仕様と照合。無根拠な順序変更や破壊的再送はしない。source/targetのpartial failure、途中キャンセル、retry/undo、既存Confirmed/active create intents、未同期master移動、例外なし/削除/時間変更/複数例外、DATE/DST/RDATE/EXDATE/COUNT/UNTILを対象に再現・反証。元の意味と既存仕様を保つ最小修正を選択。正しい処理が実装困難なケースは副作用前に安全に拒否しユーザーへ説明する選択肢も検討。仕様判断を無断で行わない。
- 既存のSaveEventsAsyncのatomic/expected snapshot/CAS/intent、Undo、confirmed operation historyとunique active operationの各経路を確認。同期済み移動/Undo後の重複・欠落を合成DBとfake APIで実証。テストで「APIリソース数」と「実際に展開される予定数」を区別。元の時間・内容・削除・例外・通知を勝手に変えない。必要な修正後、独立差分review。実機不具合発生済みとは断定しない。

## D2 — 受入モードの限定確認
- AppPaths.ConfigureAcceptanceMode/TryParse、App.OnStartup、GetSingleInstanceMutexName/GetActivationPipeName、DI、logger、GoogleCalendarApi、AcceptanceReadOnlyGoogleCalendarClient、ApplicationStartupServiceの差分を照合。通常モードscope/path/mutex/pipe互換、受付root新規・安全path、初期化前fail closed、実データ非接触、書込拒否を確認。temp parent/祖先reparse/alias、root作成競合は妥当な脅威モデルで調査し、安全性の主張を過大にしない。同一ユーザー分離はOS security sandboxではない。
- 現行TryParseとConfigureAcceptanceModeは既存rootを拒否する。したがって同一instanceの二重起動、同じ合成DBで再起動・snooze持続・restore recovery等の実GUI試験を実施できない可能性がある。通常rootにfallbackしないまま、所有証拠付きのテスト専用rootの再利用、あるいは既存テストharnessでの確認が必要か判断。無条件に任意既存rootを受理しない。必要な最小修正、合成回帰、独立レビュー。GUI操作の承認までは非GUI検証のみ。根拠ある代替自動テストで満たせるなら新機能を追加しない。
- 受入read-only wrapperはinner APIへのread/認証/clear tokensを委譲する。read-only scopeは実OAuth許可ではない。今回実ネット接続なし。テストfakeで通常modeとacceptance modeの分離・書込拒否・fixture token rootを確認。今後の実OAuthはユーザーが明示許可する範囲だけ、read-only consent・実データ持出しなし。DI/UIA修正を含め現行変更に重大問題がないか重点review。実GUIは未実施扱い。

## D3 — 検証とレビュー台帳の実整合
- GitHubのINDEPENDENT_REVIEW_COVERAGE.csvはAppPaths.csとMainViewModel.Recurrence.csが旧blobの「変更なし」、AcceptanceReadOnlyGoogleCalendarClient.csとPHASE_10C_FAILURE_DISPOSITION.csvの行がない。全体レビュー完了状態を現コードにそのまま適用できない。git ls-files/ls-treeと両台帳を照合し、53変更file＋今回変更/追加のみ最新blob/実読範囲/独立review証拠を更新。変更なしの同一blobは以前の根拠を再利用。未確認/部分/除外は正確に区別。監査台帳、TEST_CLASSIFICATION、ISSUE_REGISTER、結果資料の古い「W0別profile必須」「未実施」歴史記録は明示的に最新状態と区別し、改竄せず現状を先頭に記載。
- D1/D2の修正があれば対象test・必要なCore/Windows Debug/Release全suite、Release build、restore関連の対象試験。基準Core各555、Windows各1032。最終コードSHAでpass/fail/skip、exit、TRXを明記。テスト無効化/期待値弱体化禁止。製品変更があれば隔離FDD/SCD再生成、PowerShell fixture、manifest/checksum/license/runtime/実データ混入なしを検証。変更なしなら前回成果の証拠を同一コードblobに結び付け再利用。NU1510 ProtectedDataとアプリLICENSE未宣言は記録済みの非阻害事項として維持し、無断削除/ライセンス決定しない。通常版GUIや配布exeは起動しない。

## D4 — 終了と最終GUI受入の準備
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.mdにD1〜D3の再現、修正、反証、最終検証、最新独立レビュー範囲、残存事項を追記。管理資料を更新。GUI受入で残る項目を短い実行順のチェックリスト（起動/主要予定・ToDo/検索/移動/通知/再起動/受入OAuth別許可）としてまとめ、同一アカウント・合成fixtureで行う具体的な起動コマンドと成果物パス（秘密情報なし）を記録。現時点でGUIを起動/操作しない。
- 製品/テスト/資料の変更を必要範囲のみcommit [skip ci]、renewal/developへ非force push、remote SHA/他branch/Actions/clean確認。実施できない項目は理由を報告。ChatGPTレビュー待ちで停止し、実GUI/実OAuth/実運用への移行は別承認を待つ。
