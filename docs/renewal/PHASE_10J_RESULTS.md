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

## 2026-12-13 追加修正と再検証

基準 930103c、製品・テスト c74707afb1b7c52f6eca866191e31927120df3fa。変更7ファイルのSHA-256を専用ビルド用コピーと照合。

- 表示切替を左、前年・前月・期間・来月・来年を中央、追加・検索を右に配置。幅が不足すると中央群を重ならない位置へ移動。期間クリックで今日に戻れる。単行入力を上下中央、複数行は上揃え。予定ラベルの待機時間は800 ms。
- Superpowersによる差分レビュー依頼、完了前検証を実施。独立担当 GPT-6 Luna Low は新規パネル、XAML、関連コードとテストを確認。右寄せの懸念は配置計算を再確認して解消。修正を要する指摘なし。frontend-design未導入のためWPF実画面で確認。
- 新SCDの合成受入で Hover Test 800 を登録。月表示でラベルと空白を約184 msで連続クリックした後に詳細なし。別試行ではクリック操作開始から約474 ms以内の画像で未表示、同位置に留まると日時・件名・カレンダーが表示され、離れると閉じた。操作時間は撮影を含み、800 msの発火時刻の実測ではない。純粋なマウス移動のみの試験、別DPIは未実施。
- SDK 10.0.404、Release solution build 成功、NU1510警告3、エラー0。補助ProbeもReleaseでビルド。Core 559/559、App 1084/1084を順次実行、失敗・スキップ0。証跡は下記ルートの source 内、各テストプロジェクトの TestResults/release.trx。
- 新ルート %USERPROFILE%/.codex/toolchains/phase10j-header-1213 以下の fdd と scd に FavGCalSchedulerClone.App.exe。上記起動例の phase10j-rc を phase10j-header-1213 に置換し毎回新しいGUIDを使用。今回の実起動確認はSCD。実同期なし。
- manifestとSHA256SUMSの全件照合に成功。両版ともNuGet 18件解決、文書34件。ランタイム文書はFDD 2件、SCD 5件。文書ハッシュ一致。本体LICENSEは引き続き未宣言。

|版|manifest件数 / checksums件数|manifest SHA-256|
|---|---|---|
|FDD|65 / 66|d9eb61a6c61af4c2597dca7c0bb1bb7fbfde4534b8e0caa176ce20bcd7bbf1dc|
|SCD|522 / 523|d9473cdd275b8d433c5424d5e8dd765d78afce413c9af59fb3ac549084225077|
