# Phase 2A～2C：SQLite・同期のLinux検証基盤と重大リスクの先行修正

COMMON.mdを適用。原則GPT-6 Luna・軽、必要時のみ中。上位モデルは明示許可なしに使用しない。モデルを選択・確認できない場合はユーザー設定に従い、断定しない。3工程を連続実施し、途中確認不要。既存成果を活用し、実装と動作テストを優先する。

## 1. 開始条件
開発ブランチ renewal/develop、直近成果 b744817f37b38930ad0b1944c6302bc57044e048、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。リモートSHA、作業ツリー、AGENTS.md、指示書を確認。指示書ブランチは参照のみ。
現在は全project .NET 10、Core.Tests 68件成功、Windows Release cross-build成功。Phase 0静的監査は28完了/89部分/165未調査（基準282）。全体設計は暫定。今回の限定実装は監査と並行して許可する。
SDK10.0.404指定、rollForward=latestFeatureは完全固定ではない。現行方式を維持し、実際のSDKを記録する。既知のWindows Desktop runtime不足、NuGet CLI内部例外を無意味に再試行しない。PowerShell配布スクリプトは未実行のまま別ゲートで管理する。

## 2. Phase 2A：SQLite実装と永続化テストの分離
目的：本番CalendarRepository、atomic writer、backup等をWPFなしでLinuxから実際に使用する。コピー実装や簡略化stubによる成功は禁止。
- CalendarRepository.cs、CalendarRepositoryAtomicWriter.cs、CalendarTagAtomicWriter.cs、IEventRepository/ISettingsRepository/ITagRepository/ISyncStateRepository、関連モデル、AppPaths、TagService依存、BackupServiceを調査し、必要最小限の境界を実装する。既存Coreを純ロジック層として保持し、SQLite/ファイル/Google SDK等はInfrastructure等の適切な非WPFプロジェクトに配置する。新規層・interfaceは必要性に応じて追加し、過剰な分割を避ける。Compile Link/Removeで既存ソース位置を維持することも可。同じ型を二重コンパイルしない。
- RepositoryがTagService.IsTodoLikeとDefaultTagsを使用し、TagServiceはWPF色処理依存である。既存TodoMarkerServiceや純粋なタグ/色パレットデータを利用して依存を切る。WPF ColorConverterをInfrastructureへ移さない。既定タグ・優先度・互換APIを保持。
- CalendarRepository.InitializeAsyncのAppPaths.Ensure()は明示的なtemp DB指定時にも既定アプリ領域を作る。既定path使用時と明示path使用時を整理し、テストは専用temp directoryへ完全隔離する。既存テストの相対パス指定、cleanup、SQLite connection pool、並列実行に注意。実ユーザーデータ・token folderにアクセスしない。
- Microsoft.Data.Sqlite 10.0.8、SQLitePCLRaw.bundle_e_sqlite3 3.0.5を原則維持。DB schema、SQL、migration、dirty/CAS、WAL、Google ID、日時ticks、設定JSON/タグ、バックアップ形式を変更しない（隔離/依存分離に必要な最小変更を除く）。
- CalendarRepositoryTests、CalendarRepositoryMaintenanceTests、CalendarRepositoryMetadataResilienceTests、atomic/bulk/backup関連テストからWPF非依存ケースを実際に読んでLinux用テストに移行/リンク。旧スキーマfixture、rollback、CAS、同時編集、明示path、backup/restore preflight、失敗時の旧DB保持等を検証する。必要なら追加する。既存Windowsテストを削除しない。Windows固有fixtureは無理に移行しない。
完了：本番repository assemblyをLinuxテストで使用、移行・保存・読込・CAS・atomic書込み等の成功、WPF参照なし、Appの既存API互換、Release cross-build成功。BackupServiceの分離が大きすぎる場合は未完項目を明記しRepository優先。独立コミット。

## 3. Phase 2B：現行Google同期のLinux動作テスト
目的：大規模な同期仕様変更より先に、現在の実装の回帰検証をCloudで可能にする。
- GoogleCalendarSyncService、GoogleEventMapper、IGoogleCalendarApi/IGoogleCalendarClient、TodoReminderPolicy、SyncDiagnostics、AppSettings等の依存閉包を調査。Google SDKを含む同期サービスをWPF非依存の境界へ分離。Coreの純ロジック性を保つ。既定コンストラクターnew GoogleCalendarApi()、DI構成、公開API/名前空間、既存テストを確認。Windows OAuth/DPAPIはApp側のadapter/composition rootに留め、同期は注入可能なAPI portで実行する。互換コンストラクターが必要なら影響の小さいwrapper等を採用し、テスト用に本番と異なる分岐を作らない。
- GoogleCalendarApi内のGoogleCalendarClient（HTTP request生成・ETag・ページング）もOAuth token storeと分離する案を優先。実際のGoogle SDKを使用するfake HTTP handler等でHTTPメソッド・URL・ヘッダー・bodyを検証できる構成にする。OAuth認証・ネットワークアクセスを発生させない。Google Calendar APIの実操作禁止。
- GoogleCalendarSyncServiceTestsにはViewModel依存テストも混在するため、実際の依存とassertionを確認して純同期ケースを分離/リンクする。InitialSyncRecurrenceWindowRegressionTests、SyncPullEditRaceRegressionTests、SyncEditRaceRegressionTests、SyncCalendarMoveRaceRegressionTests、SyncConcurrentEditClassificationRegressionTests、SyncTodoCleanupEditRaceRegressionTests、RecurrenceExceptionRecoveryRegressionTests、GoogleCalendarIdentityRegressionTests等も候補。fake API＋実SQLite temp DBで動かす。既存テストの意図・検証内容を保持。重複コピーを増やさず、AssemblyInfoの並列実行設定とテスト隔離を確認。
- 既存の410回復、token進行、CAS、dirty保護、アカウント/カレンダー混同防止、繰り返し、通知cleanup、Preview/Retryのベースラインを取得。現状の挙動に疑問がある場合は再現テストと課題IDを記録し、2C対象以外の動作を変更しない。
完了：本番同期サービスと実SQLiteをLinux上で組み合わせた既存動作テストが成功すること。fake HTTPテストの実行可否も報告。Windows UI/DPAPI/実APIは未実施。1A～1Dの既存68件の回帰確認。独立コミット。

## 4. Phase 2C：データ損失リスクの低減（2A/2Bの検証成功が前提）
以下の限定修正を優先。各項目は失敗を示す回帰テストを追加してから修正し、関連テストを実行。必要な既存期待値変更は旧仕様との違いを説明し、テストを無意味に緩和しない。修正不可能な項目は根拠と残課題を記録する。

### I-001：条件付き削除
Google公式仕様 https://developers.google.com/workspace/calendar/api/guides/version-resources を確認。通常予定・繰り返し例外のDeleteにIf-Matchを付け、412は競合として扱う。使用するETagは実行計画と競合方針で許容された版とし、無条件に最新ETagを再取得して強行削除しない。ETag欠落・条件付き操作非対応の場合は安全側に保留し、無条件削除へfallbackしない。既存条件付きUpdateのfallbackも監査し、関連する安全性を確保する。CAS/dirty・local tombstone保持、token据え置き、診断/再試行の一貫性を確認。既存の明示的PreferLocalとSkipLocalDirtyの意味を区別。fake HTTPで実際のDELETEヘッダーも検証。

### I-003：404/410等の意図しない再作成防止
https://developers.google.com/workspace/calendar/api/guides/errors を確認。PushNormalEventAsyncのGet/UpdateのNotFound catchが自動Insertする経路を、既存IDを持つ編集の保留・競合/診断へ変更。リモート削除、アクセス喪失、移動、404/410 deleted、syncTokenの410を混同しない。新規ローカル予定の正規Insertは維持。削除済みを確認できる場合のtombstone確定と、404のみで存在/権限が判別不能な場合の安全な保留を区別し、deleteの404を一律に成功扱いする危険性を検証する。Google側の明示されたdeletedエラー等は公式仕様に沿って扱う。リモート再作成を許すならユーザーの明示的意思が必要。既存の手動競合解決経路が適切に対応できるか確認し、新規UIは今回は作らない。Preview/実行/Retryで不一致や無限再試行を生じさせない。ローカル本文、dirty、既存ID、tokenを保持。ResolveNotFoundActionなど関連死コード・テストの整合も確認。通常/例外、404のGet/Update/Delete、412、410、アクセス失敗、明示的新規、同時ローカル編集を実SQLite＋fakeで検証。

### I-006：繰り返しインスタンスのページング
https://developers.google.com/workspace/calendar/api/v3/reference/events/instances と https://developers.google.com/workspace/calendar/api/guides/pagination を確認。ListInstancesAsyncは現在1ページのみ、呼出し元maxResults:20。nextPageTokenに従って必要なページまで取得（契約を維持できればadapter内部で全ページ取得でも可）。元と同じ条件を維持、空ページとnext token、途中失敗、cancel、token反復時の安全性、originalStart/終日/DST/削除例外の同一性確認。対象を確定できない場合は誤ったinstanceを更新/削除せず保留。fake HTTPと同期テストで2ページ目以降の正しい対象を検証。

### 関連の限定改善
I-008のDebug.WriteLineに含まれる予定本文等の不要な機密出力を削減（ユーザー向け診断の必要情報は今回むやみに削除しない）。既存の例外や状態の誤分類を今回の修正範囲で見直す。
I-002のInsert応答喪失/DB保存失敗、I-004の全フィールド上書きは依然重大。永続Outbox、安定Google IDと所有権照合、基準snapshot・3-way merge、schema migrationが必要な可能性があるため今回は実装を急がない。再現可能な合成テスト/失敗ケース、データ境界と次の最小実装案を明確にし、重複作成や誤紐付けを防げたと主張しない。
RecurrenceExpansionService.BelongsToMasterのcalendar不一致の混同、EventDirtyFieldTrackerのtimezone-only変更の見落とし、重複Google IDでToDictionaryが失敗する可能性は実際の呼出しとテストで確認し、再現した場合は台帳へ登録。今回の対象外の仕様修正はしない。

## 5. 監査・検証・保存
- 実装対象の基準版を静的監査し、変更版もレビュー。未調査Appファイルと関連テストを優先し、既存282ファイルの台帳を実績に応じて更新する。追加project/ソースは別に変更レビュー。監査だけで実装時間を使い切らず、資料を重複生成しない。Phase 0完了と誤認させない。
- PROJECT_STATUS.mdの古い表（12/93/177）やPLATFORM_INDEPENDENCE.md等の旧TFM表記を、履歴は保持して現行状態が明確になるよう修正。TEST_CLASSIFICATION/TEST_AUDIT/ISSUE_REGISTER、SYNC_AUDIT、DATA_AUDIT、IMPLEMENTATION_PLANに実際の結果と残課題を反映。修正済み/動作検証済み/未確認を分ける。
- 2A/2B/2Cを独立コミット、各sliceの関連テスト・最終Linux全Core/Infrastructureテスト、Solution Release cross-build、git diff --check、参照依存/WPF混入・型重複・旧Windowsテストのコンパイルを確認。新規テストprojectを追加する場合はSolutionとCloud実行コマンド/既存Linux CI対象を整合させる（設定変更は必要最小限で可、Actions起動禁止）。既存build/publish互換性を確認し、必要なら一時dirでpublish（配布・リリース不可）。
- 許可：上記依存分離・本番同期/DBテスト・限定I-001/I-003/I-006/I-008修正・関連test・ビルド設定/管理文書。禁止：新DB schema/Outbox導入、広範な競合アルゴリズム変更、UI外観刷新、実Google API操作、実ユーザーデータ、OAuth/DPAPI仕様変更、main変更・PRマージ・リリース・GitHub Actions明示起動。
- 前段が失敗した場合は原因調査し、後続のデータに影響する修正を実施しない。安全な成功成果を保存し、未完了を明記。全commit [skip ci]、可能ならci.skip付きPushでrenewal/developに保存。リモートSHA確認。
- 報告：2A/2B/2Cの各完了可否、依存構成と実装、Linuxの実行/成功/失敗/skip件数、I-001/003/006/008の修正・検証結果、既存機能保持、cross-build/publish結果、監査増分、残重大課題、未実施、コミット/Push。次のDB schema/Outbox/3-way mergeの実装には進まない。
