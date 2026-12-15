# 公開前に生成した Engine を参照できるか確認する

## 修正前の失敗

[公開処理の検査記録](https://github.com/ssaattww/Devo6.WorkFlow/actions/runs/46251153738/job/141309452643) では、
`master` の `6e64a798` から CLI と Engine の `0.2.11-pre` が生成された。
CLI の導入には成功したが、.NET 8 のプロジェクトに Engine を追加する段階で
`System.Formats.Asn1` が見つからず、`NU1101` で停止した。公開処理には進んでいない。

`dotnet add package --source ./artifacts` は、生成した Engine だけでなく、
その依存パッケージも同じディレクトリだけから探す。
ここには CLI と Engine しかない。今回確認するのは参照先であり、
[依存情報の生成](https://github.com/ssaattww/Devo6.WorkFlow/issues/17) は対象外とする。
