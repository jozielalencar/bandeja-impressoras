# Avisa todos os computadores com a Bandeja de Impressoras aberta que há uma versão nova.
# Use DEPOIS de publicar a release no GitHub: cada computador confere a versão lá
# e mostra um balão "Clique aqui para atualizar". Quem estiver com o computador
# desligado recebe o aviso ao abrir o programa, se for nas próximas 12 horas.
#
# Uso: powershell -ExecutionPolicy Bypass -File tools\avisar-atualizacao.ps1

$topico = 'bandeja-impressoras-3bfd00a68371c36472f5bbc4'   # o mesmo de AvisoAtualizacao.Topico no Program.cs
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$r = Invoke-RestMethod -Method Post -Uri "https://ntfy.sh/$topico" -Body 'nova versao'
Write-Host "Aviso enviado ($($r.id))."
