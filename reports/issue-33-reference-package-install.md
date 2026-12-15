# 公開前に生成した CLI と Engine を検査する

## 修正前の失敗

[公開処理の検査記録](https://github.com/ssaattww/Devo6.WorkFlow/actions/runs/46251153738/job/141309452643) では、
`master` の `6e64a798` から CLI と Engine の `0.2.11-pre` が生成された。
CLI の導入には成功したが、.NET 8 のプロジェクトに Engine を追加する段階で
`System.Formats.Asn1` が見つからず、`NU1101` で停止した。公開処理には進んでいない。

`dotnet add package --source ./artifacts` は、生成した Engine だけでなく、
その依存パッケージも同じディレクトリだけから探す。
ここには CLI と Engine しかない。今回確認するのは参照先であり、
[依存情報の生成](https://github.com/ssaattww/Devo6.WorkFlow/issues/17) は対象外とする。

## 生成品と外部依存の取得先

CLI は依存ファイルを同梱するため、`dotnet tool install --source ./artifacts` で
今回の生成品だけを検索する。Engine は[検査専用の設定](../.github/verify-reference-package.config)で
`Devo6.WorkFlow.Engine` を `artifacts` に、他の依存を NuGet.org に割り当てる。
[NuGet の規則](https://learn.microsoft.com/nuget/consume-packages/package-source-mapping)では
完全一致が `*` に優先する。共有キャッシュにパッケージがあると取得先の指定が効かないため、
検査ごとに空のパッケージ保存先を使う。

`dotnet add --no-restore` は互換性の検査を後回しにする旨を表示する。
直後の `dotnet restore` が指定版と依存を確認し、失敗した場合はそこで止まる。
ビルド時には再取得しない。

## 検証結果

Linux で .NET SDK 8.0.428 と 10.0.404 を併用した。
`6e64a798` のソースから Release で作った同じ `0.2.11-pre` を使うと、
修正前の参照検査は `System.Formats.Asn1` の `NU1101` で終了した。

修正後の[公開前検査](../.github/workflows/publish-nuget.yml)は、最初に HTTP キャッシュも空にし、
各組のパッケージ保存先を分けて実行した。導入した4組の `.nupkg` はすべて生成品とバイト単位で一致した。

| 対象 | .NET 8 | .NET 10 |
| --- | --- | --- |
| CLI の実行 | 8.0.34、終了コード 0 | 10.0.15、終了コード 0 |
| Engine と Abstractions の型を参照 | ビルド成功 | ビルド成功 |
| Engine の外部依存 | 31 件すべて NuGet.org | 27 件すべて NuGet.org |

CLI の実行先はホストのトレース、Engine の取得先は各 `.nupkg.metadata` の `source` で照合した。
.NET 8 では `System.Formats.Asn1` 6.0.0 を NuGet.org から取得した。

| 異常条件 | 検査結果 |
| --- | --- |
| 生成品なし | CLI は指定版なし、Engine は `NU1101` |
| 生成品は 0.2.11-pre のみ、要求は 0.2.8-pre | CLI は指定版なし、Engine は `NU1102`。公開済みの版に切り替わらない |
| 外部依存の取得先を空のローカルフォルダに変更 | Engine は `NU1101` で足りない3パッケージを表示 |

5件とも終了コードは 1。NuGet への送信やリリース作成は実行していない。

## 公開せずに再検査する手順

新しい作業コピーの直下で以下を実行する。

```bash
dotnet build src/Devo6.WorkFlow.Cli -c Release
dotnet pack src/Devo6.WorkFlow.Cli -c Release --no-build -o ./artifacts \
  -p:ContinuousIntegrationBuild=true -p:PackageVersion=0.2.11-pre
dotnet pack src/Devo6.WorkFlow.Engine -c Release --no-build -o ./artifacts \
  -p:ContinuousIntegrationBuild=true -p:BuildProjectReferences=false -p:PackageVersion=0.2.11-pre
```

1. `Verify tool install` と `Verify reference package install` だけを取り出し、版の式を `0.2.11-pre` に置き換える。リポジトリ直下で各スクリプトを `bash -eo pipefail` で実行する。
2. 生成品のない一時フォルダを `artifacts` とした場合は、どちらの検査も失敗することを確認する。

## 通常点検と未確認の範囲

[実装時点（`6bfe55e6`）の3ファイル](https://github.com/ssaattww/Devo6.WorkFlow/compare/6e64a798a006d824b6ebefcc2ebf41a3caae6f58...6bfe55e6a64e96245775aa64d92e48879441f36d)を点検し、必須の修正指摘は0件だった。
旧ジョブの失敗箇所と生成品を照合し、認証と公開処理に変更がないことを確認した。
実装担当は上記4組を実際の .NET SDK で検証した。各組の HTTP キャッシュも分けて再検査し、
4組とも成功した。点検担当はスクリプトの構文を確認し、模擬コマンドで12通りの失敗を起こし、後続処理に進まず片付け処理が呼ばれることを確認した。

[実装時点の自動検査](https://github.com/ssaattww/Devo6.WorkFlow/actions/runs/49654745761)は
.NET 8 で356件、.NET 10 で491件が成功し、失敗・除外はなかった。
成果物の保存時に `actions/upload-artifact@v4` の Node.js 20 非推奨の警告が出たが、保存は成功した。
記録を加えた最終差分の点検と独立点検は、この記録を書いた時点では未完了。公開は実施していない。
