@{
guards = @(
    @{ Name = '원본과 같은 디스크 막기'; File = 'src/Frc.Core/Safety/WriteGuard.cs'; Old = 'if (disks.Any(d => d.BlockKey == key))'; New = 'if (false)'; Test = '디스크를_어떻게_섞어_꽂아도|같은_디스크' }
    @{ Name = '정체를 모르는 디스크 막기'; File = 'src/Frc.Core/Safety/WriteGuard.cs'; Old = 'if (!disks.Any(d => d.BlockKey == key) && p.Disks.Any(n => !disks.Any(d => d.Number == n && d.Identified)))'; New = 'if (false)'; Test = '디스크를_어떻게_섞어_꽂아도' }
    @{ Name = '파일을 만들기 직전에 다시 보기'; File = 'src/Frc.Core/Safety/WriteGuard.cs'; Old = "            Recheck();`n            var fs = new FileStream(full,"; New = "            var fs = new FileStream(full,"; Test = 'SafetyTests|디스크를_어떻게_섞어_꽂아도' }
    @{ Name = '가벼운 검사가 결론을 덮지 못하게'; File = 'src/Frc.Core/Store/JobStore.cs'; Old = 'if (s is CheckState.FormatOnly or CheckState.PreviewOnly &&'; New = 'if (false && s is CheckState.FormatOnly &&'; Test = '늦게_끝난_가벼운_검사' }
    @{ Name = '못 읽은 자리에 닿는 것 버리기'; File = 'src/Frc.Core/Carve/FollowUp.cs'; Old = 'e => !Touches(unread, s.Start, e) && !Touches(scan.Unread, s.Start, e)'; New = 'e => true'; Test = '읽지_못한_자리가_든_파일은' }
    @{ Name = '묶음의 뒤 사진이 없으면 통과 안 함'; File = 'src/Frc.Core/Check/JpegCheck.cs'; Old = 'if (s.Mpf.Any(m => m.At >= end && m.At + m.Size > d.Length))'; New = 'if (false)'; Test = '뒤에_이어져야_할_사진이' }
    @{ Name = '미리보기와 설명이 깨졌으면 통과 안 함'; File = 'src/Frc.Core/Check/JpegCheck.cs'; Old = 'if (s.Doubt is { } why)'; New = 'if (s.Doubt is { } why && why == "")'; Test = '큰_사진이_멀쩡해도' }
    @{ Name = '못 읽은 자리가 든 파일은 의심'; File = 'src/Frc.Core/Store/JobStore.cs'; Old = 'WHERE state NOT IN (5,6) AND marks&1024"'; New = 'WHERE 1=0 AND state NOT IN (5,6) AND marks&1024"'; Test = 'DeviceLostTests|ReviewTests|JobTests|AuditTests|SearchTests|장애를_겹쳐도' }
    @{ Name = '구조 따라가기의 일의 한도'; File = 'src/Frc.Core/Carve/StructureScan.cs'; Old = 'long _left = Math.Max(1L << 30, length > long.MaxValue / 8 ? long.MaxValue / 2 : length * 6), _seen;'; New = 'long _left = long.MaxValue / 2, _seen;'; Test = '머리마다_끝까지' }
    @{ Name = '실제로 읽은 양도 세기'; File = 'src/Frc.Core/Carve/StructureScan.cs'; Old = '_left -= n + _w.Loaded - _seen;'; New = '_left -= n;'; Test = '따라간_길이는_짧아도' }
    @{ Name = '검사하는 양의 한도'; File = 'src/Frc.Core/Carve/FollowUp.cs'; Old = 'if (work > _left)'; New = 'if (false)'; Test = '같은_내용을_되풀이해' }
    @{ Name = '한 자리의 후보 수 한도'; File = 'src/Frc.Core/Carve/StructureScan.cs'; Old = '> MaxSameStart)'; New = '> int.MaxValue - 1)'; Test = '끝_표시가_모두_같은_자리를' }
    @{ Name = '저장하는 중인 것은 빼지 않기'; File = 'src/Frc.Core/Store/JobStore.cs'; Old = 'if (saving() || '; New = 'if ('; Test = '저장하는_중이거나|바꾸기_직전에' }
    @{ Name = '찾는 동안에는 끝났다는 말을 지우기'; File = 'src/Frc.Core/Jobs/RecoveryJob.cs'; Old = 'Store.Set("deep_end", "Running");'; New = ''; Test = '다시_하던_정밀_검색이' }
    @{ Name = '지금 있는 파일에 걸치면 통과 안 함'; File = 'src/Frc.Core/Store/JobStore.cs'; Old = 'WHERE state=4 AND marks&2048 AND'; New = 'WHERE 1=0 AND state=4 AND marks&2048 AND'; Test = '지금_있는_파일의_자리에_걸친' }
    @{ Name = '진짜 장치를 엔진이 열 수 있는 이름으로'; File = 'src/Frc.Core/Engines/PhotoRecEngine.cs'; Old = '"/cmd", name, command]'; New = '"/cmd", src.Path, command]'; Test = '진짜_볼륨에서_정밀_검색을' }
    @{ Name = '보지 못한 끝부분 알리기'; File = 'src/Frc.Core/Engines/PhotoRecEngine.cs'; Old = 'Gaps = end == CarveEnd.Completed ? unseen : ""'; New = 'Gaps = ""'; Test = '끝부분을' }
    @{ Name = '다른 장치를 열었으면 결과 버리기'; File = 'src/Frc.Core/Engines/PhotoRecEngine.cs'; Old = 'public bool Wrong => Size is { } s &&'; New = 'public bool Wrong => Size is { } s && s < 0 &&'; Test = '다른_장치를_열었으면|다른_장치의_결과는' }
    @{ Name = '검색 도중 장치가 사라진 것 알리기'; File = 'src/Frc.Core/Jobs/RecoveryJob.cs'; Old = 'SetStatus(SourceLost ? JobStatus.Unplugged :'; New = 'SetStatus('; Test = 'DeviceLostTests' }
)
}
