# Standalone ground truth. No engine, product or Windows image encoder.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Root){throw 'Choose a new folder'}
$rootDir=(New-Item -ItemType Directory $Root).FullName
$null=New-Item -ItemType Directory "$rootDir\truth","$rootDir\input"
function Get-Digest([byte[]]$Data) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Data)).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
}
foreach($seed in 71437,99661) {
    $rand=[Random]::new($seed)
    $image=[byte[]]::new(4MB)
    $rand.NextBytes($image)
    $items=foreach($i in 0..11) {
        $le=($i%2 -eq 0)
        $count=1+$i%3
        $stream=[IO.MemoryStream]::new()
        function Write-Number([uint32]$Value,[int]$Bytes=4) {
            $raw=[BitConverter]::GetBytes($Value)[0..($Bytes-1)]
            if(!$le){[array]::Reverse($raw)}
            $stream.Write($raw,0,$Bytes)
        }
        if($le){Write-Number 0x4949 2}else{Write-Number 0x4d4d 2}
        Write-Number 42 2
        Write-Number 8
        $pages=foreach($page in 1..$count) {
            $w=$rand.Next(60,180); $h=$rand.Next(80,160)
            $pixels=[byte[]]::new(($w*$h));$rand.NextBytes($pixels)
            $start=$stream.Position+114
            Write-Number 9 2
            $tags=[ordered]@{'256'=$w;'257'=$h;'258'=8;'259'=1;'262'=1;'273'=$start;'277'=1;'278'=$h;'279'=$pixels.Length}
            foreach($tag in $tags.Keys) {
                Write-Number $tag 2
                $short=$tag -in '258','259','262','277'
                if($short){Write-Number 3 2}else{Write-Number 4 2}
                Write-Number 1
                if($short){ Write-Number $tags[$tag] 2;Write-Number 0 2 }else{Write-Number $tags[$tag]}
            }
            if($page -lt $count){Write-Number ($start+$pixels.Length+($pixels.Length%2))}else{Write-Number 0}
            $stream.Write($pixels,0,$pixels.Length)
            if($page -lt $count -and $pixels.Length%2){$stream.WriteByte(0)}
            @{page=$page;width=$w;height=$h;pixels=(Get-Digest $pixels)}
        }
        $data=$stream.ToArray();$stream.Dispose()
        $offset=512+262144*$i
        $data.CopyTo($image,$offset)
        $overwrite=@()
        if($i -eq 11){[Array]::Clear($image,($offset+250),128);$overwrite+=@{offset=($offset+250);length=128}}
        @{path="DCIM/$seed/$i.tif";size=$data.Length;sha256=(Get-Digest $data);runs=@(@{offset=$offset;length=$data.Length});overwritten=$overwrite;pages=@($pages)}
    }
    @{seed=$seed;sha256=(Get-Digest $image);items=$items} | ConvertTo-Json -Depth 8 | Set-Content "$rootDir\truth\$seed.json" -Encoding UTF8
    $file="$rootDir\input\$seed.img"
    [IO.File]::WriteAllBytes($file,$image)
    (Get-Item $file).IsReadOnly=$true
}
