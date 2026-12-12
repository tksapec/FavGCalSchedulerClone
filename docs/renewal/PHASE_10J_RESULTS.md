# Phase 10J 画面修正とWindows受入記録

2026-12-12。renewal/develop の 167b4e1 から修正。製品・テストの最終SHAは de950186938f2a0cf7357e42e3709a0d70e7d0a1。指示 544b28d は参照のみ。FR-01～04、同期仕様、低解像度は対象外。

## 実画面と変更範囲

修正前は利用者報告とソースを照合。旧版の実効値は直接計測していない。新規の合成受入モードでComputer Useにより目視した。下記は取得画像サイズであり、物理解像度、DPI、WPF ActualWidth/DesiredSize の測定値ではない。

|ID|原因と対処|観察|
|---|---|---|
|UI-01|濃紺 #243447 と標準ToolBarの前景が不調和。システム色の明るい面と対になる文字色、枠、選択時の太字、フォーカス枠と押下変位を指定。|月の選択と非選択ボタンが判別可能。調整中の受入版で週・日への選択変更と期間ラベルを確認。|
|UI-02|連続したボタンにグループの境界がない。表示、移動、追加、検索を縦線と余白で分離。補助項目は従来のoverflow。|最終FDDの通常約1167×714、最大化1536×816で検索まで1段。|
|UI-03|3等分した1列から今日ボタンの幅が引かれていた。日付を2列、DatePicker最小136 DIP、終日は時間ショートカット行へ。左右の最小幅に合わせて折り返す。ToDo共通部品は変更なし。|最終FDDの追加・編集約931×570。左に時刻、右にアラーム。2026/12/31～2027/01/01を手入力し日数2、登録後の月表示と編集再表示で両日を確認。アイコンと今日ボタンの干渉なし。|
|UI-04|高さ26 DIPに暗黙スタイルの最小30＋上下4 DIP。動的追加をXAMLに集約し自動高さ、専用最小24 DIP、長文省略と全文ツールチップに変更。|最終FDDで週番号、保存メッセージ、同期、通知と進捗枠に縦切れなし。日付欄末尾の経過日数は横方向に省略される。|

Superpowers systematic-debugging、TDD、requesting-code-review、verification-before-completion を使用。frontend-designはローカルに見つからず、WPFの実表示で代替。独立レビューはGPT-6 Luna Lowで4ファイルと再調整を確認。重大指摘なし。幅・フォントによる省略や主要ボタンの収まりは追加確認対象。回帰テストは構造検査で、修正前に失敗。実画面の合否とは区別する。

## 配布候補

新規出力 %USERPROFILE%\.codex\toolchains\phase10j-rc 以下の fdd / scd 各フォルダに FavGCalSchedulerClone.App.exe。SDK 10.0.404、win-x64。ビルド用コピー4変更ファイルのSHA-256を作業ツリーと照合。旧版を上書きしていない。

|種別|manifest件数 / checksums行数|NuGet文書 / runtime文書|manifest SHA-256|
|---|---|---|---|
|FDD (.NET 10 Desktop x64別途必要)|65 / 66|34 / 2|6ed4677cf3e8c75ad5505da67c551a98da3ba56a1b6762e2c90742b2c9f0b909|
|SCD|522 / 523|34 / 5|3bfae59bb84a53900ff469a24a646b7ed730e672d0c19493870b5d68ab0d129a|

全ファイル集合、SHA-256、ライセンス文書ハッシュ一致。各18パッケージで不明0。本体LICENSE未宣言。公開・運用移行なし。

## 手動再確認

前回資料の起動記述を訂正。毎回未作成の一時rootと新しい同一GUIDの組を使用し、使い回さない。下記を毎回まとめて実行。FDD確認時はscdをfddに変更。

~~~powershell
$id = [guid]::NewGuid().ToString('N')
$root = Join-Path $env:TEMP "FavGCalSchedulerClone-acceptance-$id"
& "$env:USERPROFILE\.codex\toolchains\phase10j-rc\scd\FavGCalSchedulerClone.App.exe" "--acceptance-root=$root" "--acceptance-id=$id"
~~~

タイトルの「受入試験」を確認。実同期・認証・実データ利用は禁止。通常幅と最大化で4群の視認性、Tab、hover、押下、補助メニューを確認。補助メニューは途中版でアクティブ化に失敗。年越し予定で今日、カレンダー選択、終日、時間ボタン、複数アラームを確認。長文の全文表示、処理中・エラー時の下端、別倍率、SCD実起動は未確認。GUI全体は最終合格扱いにせずChatGPTレビュー待ち。

## Release検証

- Windows Release solution build 成功、エラー0、既知NU1510警告3件。途中版では別プロセス試験用DatabaseRestoreCoordinationProbeのRelease出力がなくCore 558/559。最終環境で同ヘルパーのReleaseビルドを明示実行。最終Core 559/559、スキップ0。
- 最終Appは他の実行と重なった初回1081/1084。設定保存、復元後リマインダー、ToDo編集失敗時Undoの3件で一時ファイル削除時にIOException。途中版にも同種の削除失敗あり。ロック元は未特定。全プロセスの試験終了後、同じ最終バイナリで dotnet test FavGCalSchedulerClone.Tests -c Release --no-build を単独実行し1084/1084、スキップ0 (従来1083＋今回1)。一時ファイル競合の再発余地あり。テストの除外や製品変更なし。
- 証跡は phase10j-rc/source 内の各テストプロジェクトの TestResults (App単独実行は isolated.trx)。受入用に起動した3プロセスはパスと受入引数を確認して終了。
