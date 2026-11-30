# UO Offline GM 명령어 가이드

`ce5jsk-lab/uo-offline` 및 기반 ModernUO 소스에 등록된 모든 인게임 명령어를 정리한 문서입니다.
인게임 채팅창에 명령어 접두사 `[`를 붙여 입력합니다. (예: `[Props`, `[Add Gold 1000`)

> **권한(AccessLevel) 안내**
> - `Player`: 일반 플레이어 이상
> - `Counselor`: 상담원 이상
> - `GameMaster`: GM 이상
> - `Administrator`: 관리자 이상
> - `Developer`: 개발자 이상
> - `Owner`: 서버 소유자 전용
> - `BaseCommand`: 대상 지정·조건부 일괄 실행(`Prefix` 등)을 지원하는 공통 명령어 체계(통상 `Counselor`~`GameMaster` 이상 사용)

---

## 목차
1. [자주 쓰는 핵심 GM 명령어 Top 30](#자주-쓰는-핵심-gm-명령어-top-30)
2. [카테고리별 전체 명령어 사전](#카테고리별-전체-명령어-사전)
   - [1. 이동 · 위치 · 시야](#1-이동--위치--시야)
   - [2. 아이템 · 생성 · 복제 · 건축](#2-아이템--생성--복제--건축)
   - [3. 캐릭터 · 속성 · 스킬 · 마법 · 제작](#3-캐릭터--속성--스킬--마법--제작)
   - [4. 플레이어 · 제재 · 상담 · 길드 · 하우징](#4-플레이어--제재--상담--길드--하우징)
   - [5. 월드 · 퀘스트 · 팩션 · 챔피언 · 제너레이터](#5-월드--퀘스트--팩션--챔피언--제너레이터)
   - [6. 서버 관리 · 저장 · 네트워크 · 피처 플래그](#6-서버-관리--저장--네트워크--피처-플래그)
   - [7. uo-offline 전용: 봇 관리 · 패널 · AI · 경제 · 테스트](#7-uo-offline-전용-봇-관리--패널--ai--경제--테스트)
   - [8. uo-offline 전용: 내비게이션 · 존 · 웨이포인트 · HPA · 필드 디버그](#8-uo-offline-전용-내비게이션--존--웨이포인트--hpa--필드-디버그)

---

## 자주 쓰는 핵심 GM 명령어 Top 30

인게임에서 가장 자주 쓰이는 명령어 30선을 우선순위로 모았습니다.

| 순위 | 명령어 (별칭) | 권한 | 한 줄 설명 | 사용 예시 |
| :-: | :--- | :--- | :--- | :--- |
| 1 | `Props` | `Counselor` | 타겟으로 지정한 대상(캐릭터·아이템)의 속성창 Gump 열기 | `[Props` |
| 2 | `Set` | `BaseCommand` | 타겟 대상의 특정 속성(Property) 값을 직접 변경 | `[Set HitsMax 500` / `[Set Blessed True` |
| 3 | `Get` | `BaseCommand` | 타겟 대상의 특정 속성 값 조회 | `[Get Str` / `[Get Name` |
| 4 | `Add` | `BaseCommand` | 지정한 위치에 아이템이나 NPC 생성 | `[Add Gold 5000` / `[Add BankCheck 10000` |
| 5 | `AddToPack` (`AddToCont`) | `BaseCommand` | 대상의 백팩 또는 컨테이너 안에 아이템 바로 생성 | `[AddToPack RecallRune` |
| 6 | `Delete` (`Remove`, `Rm`) | `BaseCommand` | 타겟으로 지정한 아이템이나 NPC 삭제 | `[Delete` / `[Rm` |
| 7 | `Go` | `Counselor` | 지역 선택 메뉴 또는 지정 좌표/맵으로 즉시 이동 | `[Go` / `[Go 1430 1690 0` |
| 8 | `Teleport` (`Tele`) | `BaseCommand` | 타겟으로 지정한 좌표로 즉시 순간이동 | `[Tele` |
| 9 | `Where` | `Counselor` | 현재 내 위치의 지역명·좌표 확인 | `[Where` |
| 10 | `WhoList` (`Who`) | `Counselor` | 현재 서버에 접속 중인 플레이어 목록 Gump 열기 (소환 가능) | `[Who` / `[WhoList` |
| 11 | `Hide` (`Unhide`) | `BaseCommand` | GM 캐릭터 은신 또는 은신 해제 | `[Hide` / `[Unhide` |
| 12 | `Dupe` | `GameMaster` | 타겟 아이템을 그대로 복제 | `[Dupe` / `[Dupe 5` |
| 13 | `DupeInBag` | `GameMaster` | 타겟 아이템을 복제해 가방 안에 바로 넣기 | `[DupeInBag` |
| 14 | `AllSpells` | `GameMaster` | 타겟 스펠북에 모든 마법 채우기 | `[AllSpells` |
| 15 | `LearnAllRecipes` | `GameMaster` | 타겟 캐릭터에게 모든 제작 레시피 습득시키기 | `[LearnAllRecipes` |
| 16 | `SetSkill` | `GameMaster` | 타겟의 특정 스킬 수치 설정 | `[SetSkill Magery 100` |
| 17 | `SetAllSkills` | `GameMaster` | 타겟의 모든 스킬 수치를 일괄 설정 | `[SetAllSkills 100` |
| 18 | `Skills` | `Counselor` | 타겟 캐릭터의 스킬 편집 메뉴 열기 | `[Skills` |
| 19 | `Kill` / `Resurrect` (`Res`) | `BaseCommand` | 타겟 대상 처치 또는 부활 | `[Kill` / `[Res` |
| 20 | `GmPanel` (`BotPanel`) | `GameMaster` | `uo-offline` 전용 GM 및 봇 통합 관리 패널 열기 | `[GmPanel` / `[BotPanel` |
| 21 | `SpawnBot` | `GameMaster` | 지정한 위치에 플레이어 봇 즉시 생성 | `[SpawnBot mage grandmaster Jerry` |
| 22 | `OllamaChat` | `GameMaster` | Ollama 연동 AI 봇 채팅 테스트/관리 | `[OllamaChat test 안녕` |
| 23 | `BotWhere` | `GameMaster` | 특정 봇 또는 전체 봇의 현재 위치 조회 | `[BotWhere` |
| 24 | `BotGoto` | `GameMaster` | 지정한 봇이 있는 위치로 GM 이동 | `[BotGoto <봇이름>` |
| 25 | `BotGuilds` | `GameMaster` | 봇 길드 현황 조회 및 관리 | `[BotGuilds` |
| 26 | `BotInfo` | `GameMaster` | 특정 봇의 상태·목표 등 상세 정보 조회 | `[BotInfo` |
| 27 | `ClearBots` | `GameMaster` | 월드에 생성된 봇 일괄 정리 | `[ClearBots` |
| 28 | `Wipe` (`WipeItems`, `WipeNPCs`) | `GameMaster` | 지정 범위 내 오브젝트(아이템/NPC/멀티) 일괄 삭제 | `[Wipe` / `[WipeItems` |
| 29 | `Save` | `Administrator` | 현재 월드 데이터 즉시 저장 | `[Save` |
| 30 | `Admin` | `Administrator` | 서버 관리자 전용 Gump 열기 | `[Admin` |

---

## 카테고리별 전체 명령어 사전

### 1. 이동 · 위치 · 시야

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `Go` | `Counselor` | 지역 목록 Gump 또는 지정 좌표/맵으로 이동 | `Handlers.cs` |
| `Where` | `Counselor` | 현재 위치의 지역명·좌표 확인 | `Handlers.cs` |
| `Location` (`Loc`, `Pos`) | `BaseCommand` | 현재 위치의 좌표(`X, Y, Z`) 및 맵 확인 | `LocationCommand.cs` |
| `Teleport` (`Tele`) | `BaseCommand` | 타겟으로 지정한 지점으로 순간이동 | `Commands.cs` |
| `Move` | `GameMaster` | 타겟 대상을 지정한 방향/오프셋으로 이동 | `Handlers.cs` |
| `Hide` (`Unhide`) | `BaseCommand` | 캐릭터 은신 / 은신 해제 전환 | `Commands.cs` |
| `Vis` | `Counselor` | 은신 중에도 나를 볼 수 있는 대상 목록에 추가 | `VisibilityList.cs` |
| `VisClear` | `Counselor` | 내 시야 허용 목록(`VisList`) 전체 초기화 | `VisibilityList.cs` |
| `VisList` | `Counselor` | 현재 나를 볼 수 있도록 허용된 대상 목록 확인 | `VisibilityList.cs` |
| `Dismount` | `BaseCommand` | 타겟 대상을 탈것에서 강제 하차 | `Commands.cs` |
| `OpenBrowser` (`OB`) | `BaseCommand` | 타겟 플레이어 클라이언트에 지정 URL 웹 브라우저 열기 | `Commands.cs` |

---

### 2. 아이템 · 생성 · 복제 · 건축

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `Add` | `BaseCommand` | 지정 타입의 아이템 또는 NPC 생성 | `Commands.cs` |
| `AddMenu` | `GameMaster` | 카테고리별 아이템/NPC 생성 메뉴 Gump 열기 | `AddGump.cs` |
| `AddToPack` (`AddToCont`) | `BaseCommand` | 타겟의 백팩 또는 지정 컨테이너 안에 아이템 생성 | `Commands.cs` |
| `BringToPack` | `BaseCommand` | 타겟 아이템을 내 백팩으로 가져오기 | `Commands.cs` |
| `Delete` (`Remove`, `Rm`) | `BaseCommand` | 타겟 오브젝트(아이템/NPC) 삭제 | `Commands.cs` |
| `Dupe` | `GameMaster` | 타겟 아이템 복제 | `Dupe.cs` |
| `DupeInBag` | `GameMaster` | 타겟 아이템을 복제하여 가방 안에 넣기 | `Dupe.cs` |
| `AddDoor` | `GameMaster` | 문(Door) 배치용 Gump 열기 | `AddDoorGump.cs` |
| `Link` | `GameMaster` | 두 개의 문(이중문 등)을 서로 연결 | `BaseDoor.cs` |
| `ChainLink` | `GameMaster` | 여러 개의 문을 연쇄적으로 연결 | `BaseDoor.cs` |
| `Flip` | `GameMaster` | 타겟 아이템/장식물의 방향 회전 | `FlippableAttribute.cs` |
| `Tile` | `GameMaster` | 지정 영역 바닥에 타일/아이템 일괄 배치 | `Add.cs` |
| `TileAvg` | `GameMaster` | 영역 내 평균 Z 높이에 맞춰 `Tile` 배치 | `Add.cs` |
| `TileRXYZ` | `GameMaster` | 상대 좌표(`RXYZ`) 기준으로 `Tile` 배치 | `Add.cs` |
| `TileXYZ` | `GameMaster` | 지정 좌표(`XYZ`) 기준으로 `Tile` 배치 | `Add.cs` |
| `TileZ` | `GameMaster` | 지정 Z 높이에 맞춰 `Tile` 배치 | `Add.cs` |
| `Outline` | `GameMaster` | 지정 영역 테두리에만 아이템 일괄 배치 | `Add.cs` |
| `OutlineAvg` | `GameMaster` | 영역 내 평균 Z 높이에 맞춰 `Outline` 배치 | `Add.cs` |
| `OutlineRXYZ` | `GameMaster` | 상대 좌표(`RXYZ`) 기준으로 `Outline` 배치 | `Add.cs` |
| `OutlineXYZ` | `GameMaster` | 지정 좌표(`XYZ`) 기준으로 `Outline` 배치 | `Add.cs` |
| `OutlineZ` | `GameMaster` | 지정 Z 높이에 맞춰 `Outline` 배치 | `Add.cs` |
| `AddonGen` | `Administrator` | 월드 오브젝트 영역을 애드온(Addon) 코드로 추출 | `AddonGenerator.cs` |
| `DesignInsert` | `BaseCommand` | 커스텀 하우스 디자인에 아이템 삽입 | `DesignInsert.cs` |
| `RandomTalisman` | `GameMaster` | 무작위 옵션의 탈리스만 생성 | `BaseTalisman.cs` |
| `Restock` | `BaseCommand` | 타겟 상인 NPC의 판매 재고 즉시 보충 | `Commands.cs` |
| `Wipe` | `GameMaster` | 지정 범위 내 모든 아이템·NPC·멀티 일괄 삭제 | `Wipe.cs` |
| `WipeItems` | `GameMaster` | 지정 범위 내 아이템만 일괄 삭제 | `Wipe.cs` |
| `WipeMultis` | `GameMaster` | 지정 범위 내 멀티(집/배 등)만 일괄 삭제 | `Wipe.cs` |
| `WipeNPCs` | `GameMaster` | 지정 범위 내 NPC만 일괄 삭제 | `Wipe.cs` |
| `ClearAll` | `Owner` | 현재 서버 전체 월드의 아이템·모바일 초기화 | `ClearCommands.cs` |
| `ClearFacet` | `Owner` | 현재 위치한 맵(Facet) 전체 오브젝트 초기화 | `ClearCommands.cs` |
| `ClearXY` | `Owner` | 특정 X/Y 좌표 범위의 오브젝트 초기화 | `ClearCommands.cs` |

---

### 3. 캐릭터 · 속성 · 스킬 · 마법 · 제작

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `Props` | `Counselor` | 타겟 대상의 속성(Properties) 편집 Gump 열기 | `Properties.cs` |
| `Get` | `BaseCommand` | 타겟 대상의 특정 속성 값 조회 | `Commands.cs` |
| `GetType` | `BaseCommand` | 타겟 대상의 C# 클래스 타입명 확인 | `Commands.cs` |
| `Set` | `BaseCommand` | 타겟 대상의 특정 속성 값 수정 | `Commands.cs` |
| `Increase` (`Inc`) | `BaseCommand` | 타겟의 숫자형 속성 값을 지정 수치만큼 증감 | `Commands.cs` |
| `Kill` / `Resurrect` (`Res`) | `BaseCommand` | 타겟 대상 처치 또는 부활 | `Commands.cs` |
| `Count` | `BaseCommand` | 조건/영역에 해당하는 대상 개수 집계 | `Commands.cs` |
| `Condition` | `BaseCommand` | 일괄 명령(`Prefix`)에 조건 필터 적용 | `Commands.cs` |
| `Interface` | `BaseCommand` | 대상 목록을 조회하고 관리하는 인터페이스 Gump 열기 | `Interface.cs` |
| `Batch` | `Counselor` | 여러 명령을 묶어서 순차 실행하는 배치 Gump 열기 | `Batch.cs` |
| `Batch` | `BaseCommand` | 선택된 다수 대상에 대해 배치 명령 일괄 실행 | `Batch.cs` |
| `Skills` | `Counselor` | 타겟 캐릭터의 스킬 목록·수치 편집 Gump 열기 | `SkillsMenu.cs` |
| `GetSkill` | `GameMaster` | 타겟의 특정 스킬 수치 확인 | `Skills.cs` |
| `SetSkill` | `GameMaster` | 타겟의 특정 스킬 수치 설정 | `Skills.cs` |
| `SetAllSkills` | `GameMaster` | 타겟의 모든 스킬 수치를 동일 값으로 일괄 설정 | `Skills.cs` |
| `AllSpells` | `GameMaster` | 타겟 스펠북에 모든 마법 채우기 | `Spellbook.cs` |
| `Cast` | `Counselor` | 지정한 주문 즉시 시전 | `Handlers.cs` |
| `LearnAllRecipes` | `GameMaster` | 타겟 캐릭터에게 모든 제작 레시피 습득 | `Recipes.cs` |
| `ForgetAllRecipes` | `GameMaster` | 타겟 캐릭터의 모든 제작 레시피 초기화 | `Recipes.cs` |
| `ResetStaffDress` | `Counselor` | 스태프 캐릭터의 기본 복장/장비 재지급 | `ResetStaffDress.cs` |
| `PrivSound` | `BaseCommand` | 타겟 플레이어에게만 특정 사운드 재생 | `Commands.cs` |
| `Tell` | `BaseCommand` | 타겟 플레이어에게 시스템 메시지 전송 | `Commands.cs` |
| `Message` (`Msg`) | `BaseCommand` | 타겟 플레이어에게 개인 안내 메시지 전송 | `Commands.cs` |
| `BCast` | `GameMaster` | 서버 전체 플레이어에게 공지 메시지 브로드캐스트 | `Handlers.cs` |
| `SMsg` | `Counselor` | 스태프 전용 채팅 메시지 전송 | `Handlers.cs` |

---

### 4. 플레이어 · 제재 · 상담 · 길드 · 하우징

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `WhoList` (`Who`) | `Counselor` | 현재 접속 중인 플레이어 목록 및 관리 Gump 열기 | `WhoGump.cs` |
| `Pages` | `Counselor` | 플레이어가 접수한 헬프 페이지(문의) 대기열 열기 | `PageQueue.cs` |
| `Comments` | `Counselor` | 타겟 계정의 스태프 메모(코멘트) 조회·작성 | `CommentsGump.cs` |
| `Jail` | `GameMaster` | 타겟 플레이어를 감옥에 수감 | `JailSystem.cs` |
| `Unjail` | `GameMaster` | 감옥에 수감된 플레이어 석방 | `JailSystem.cs` |
| `JailInfo` | `Counselor` | 감옥 수감 현황 및 상세 정보 조회 | `JailSystem.cs` |
| `JailRecord` | `Player` | 본인의 감옥 수감 기록 확인 | `JailSystem.cs` |
| `Ban` (`Kick`) | `BaseCommand` | 타겟 플레이어 계정 차단 또는 강제 접속 종료 | `Commands.cs` |
| `Firewall` | `BaseCommand` | IP 방화벽 차단 규칙 추가/관리 | `Commands.cs` |
| `HWInfo` | `GameMaster` | 타겟 플레이어의 클라이언트 하드웨어 정보 확인 | `HardwareInfo.cs` |
| `ValidateName` | `Administrator` | 이름 규칙(금칙어/중복 등) 유효성 검사 | `NameVerification.cs` |
| `GuildProps` | `Counselor` | 타겟이 속한 길드의 속성창 열기 | `Guild.cs` |
| `ListenToParty` | `GameMaster` | 특정 파티의 대화 내용 감청(모니터링) | `Party.cs` |
| `RefreshHouse` | `BaseCommand` | 타겟 집의 부패(Decay) 타이머 갱신 | `Commands.cs` |
| `ViewHouses` | `GameMaster` | 특정 플레이어/계정이 소유한 집 목록 Gump 열기 | `ViewHousesGump.cs` |
| `TraceLockdown` | `BaseCommand` | 타겟 집의 락다운/보안 아이템 상태 추적 | `Commands.cs` |
| `SpeechLog` | `Counselor` | 타겟 플레이어의 최근 채팅(Speech) 로그 조회 | `SpeechLog.cs` |
| `Password` | `Player` | 현재 계정의 비밀번호 변경 | `AccountHandler.cs` |
| `StaffAccess` | `Player` | 스태프 계정의 권한 레벨 전환/확인 | `StaffAccess.cs` |
| `HelpInfo` | `Player` | 사용 가능한 명령어 도움말 목록 확인 | `HelpInfo.cs` |
| `Time` | `Player` | 현재 인게임 시간 및 서버 시간 확인 | `ShardTime.cs` |

---

### 5. 월드 · 퀘스트 · 팩션 · 챔피언 · 제너레이터

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `CheckGuarded` | `GameMaster` | 현재 위치 지역이 경비병 보호 구역(Guarded)인지 확인 | `GuardedRegion.cs` |
| `SetGuarded` | `Administrator` | 현재 위치 지역의 보호 구역 여부 설정 | `GuardedRegion.cs` |
| `ToggleGuarded` | `Administrator` | 현재 위치 지역의 보호 구역 설정 토글 | `GuardedRegion.cs` |
| `GlobalLight` | `GameMaster` | 월드 전체 글로벌 광원(낮/밤 밝기) 강제 설정 | `LightCycle.cs` |
| `TownCriers` | `GameMaster` | 마을 포고꾼(Town Crier) 공지 메시지 관리 Gump 열기 | `TownCrier.cs` |
| `GrantTownSilver` | `Administrator` | 팩션 마을에 실버 지급 | `Town.cs` |
| `FactionCommander` | `Administrator` | 팩션 사령관 지정/관리 | `Faction.cs` |
| `FactionElection` | `GameMaster` | 팩션 선거 상태 제어/진행 | `Faction.cs` |
| `FactionItemReset` | `Administrator` | 팩션 전용 아이템 초기화 | `Faction.cs` |
| `FactionReset` | `Administrator` | 전체 팩션 시스템 초기화 | `Faction.cs` |
| `FactionTownReset` | `Administrator` | 팩션 점령 마을 상태 초기화 | `Faction.cs` |
| `GenerateFactions` | `Developer` | 월드에 팩션 관련 오브젝트·NPC 생성 | `Generator.cs` |
| `ClearChampByRegion` | `Administrator` | 특정 지역(Region)의 챔피언 스폰 정리 | `ChampionCommands.cs` |
| `ClearChampByTarget` | `Administrator` | 타겟으로 지정한 챔피언 스폰 정리 | `ChampionCommands.cs` |
| `GenChamps` | `Developer` | 월드 기본 챔피언 스포너 일괄 생성 | `GenChamps.cs` |
| `ViewQuests` | `BaseCommand` | 타겟 캐릭터의 진행 중인 ML 퀘스트 목록 확인 | `MLQuestSystem.cs` |
| `ViewMLContext` | `BaseCommand` | 타겟 캐릭터의 ML 퀘스트 컨텍스트 확인 | `MLQuestSystem.cs` |
| `MLQuestsInfo` | `Administrator` | ML 퀘스트 시스템 전체 통계/정보 확인 | `MLQuestSystem.cs` |
| `InvalidQuestItems` | `Administrator` | 유효하지 않은 퀘스트 아이템 점검/정리 | `MLQuestSystem.cs` |
| `SaveQuest` | `Administrator` | 특정 ML 퀘스트 데이터 저장 | `MLQuestSystem.cs` |
| `SaveAllQuests` | `Administrator` | 전체 ML 퀘스트 데이터 저장 | `MLQuestSystem.cs` |
| `SpawnAdmin` | `GameMaster` | 스포너 통합 관리 컨트롤러 Gump 열기 | `SpawnerControllerGump.cs` |
| `WayPointSeq` | `GameMaster` | 웨이포인트(WayPoint) 순차 연결 배치 | `WayPoint.cs` |
| `ToTAdmin` | `Administrator` | Treasures of Tokuno 이벤트 관리자 Gump 열기 | `ToTAdminGump.cs` |
| `Decorate` | `Developer` | 월드 기본 장식물 일괄 생성 | `Decorate.cs` |
| `DecorateMag` | `Developer` | 마진시아(Magincia) 장식물 생성 | `DecorateMag.cs` |
| `DoorGen` | `Developer` | 월드 기본 문(Door) 일괄 생성 | `DoorGenerator.cs` |
| `DragEffects` | `Developer` | 내부 디버그/테스트용 (드래그 이펙트 관련) | `DragEffects.cs` |
| `ExportWSC` | `Developer` | 월드 오브젝트를 WSC 형식으로 내보내기 | `ExportWSC.cs` |
| `GenCommands` | `Developer` | 월드 생성 관련 명령어 일괄 실행/안내 | `GenCommands.cs` |
| `GenGauntlet` | `Developer` | 둠 건틀릿(Doom Gauntlet) 생성 | `GenGauntlet.cs` |
| `RemGauntlet` | `Developer` | 둠 건틀릿 제거 | `GenGauntlet.cs` |
| `GenKhaldun` | `Developer` | 칼둔(Khaldun) 퍼즐·요소 생성 | `KhaldunGen.cs` |
| `GenLeverPuzzle` | `Developer` | 둠 레버 퍼즐 생성 | `LeverPuzzleController.cs` |
| `GenStealArties` | `Developer` | 도둑질 가능 아티팩트(Stealable Artifacts) 생성 | `StealableArtifacts.cs` |
| `RemoveStealArties` | `Developer` | 도둑질 가능 아티팩트 제거 | `StealableArtifacts.cs` |
| `MoonGen` | `Developer` | 공용 문게이트(Public Moongate) 일괄 생성 | `PublicMoongate.cs` |
| `SecretLocGen` | `Developer` | 비밀 상자/위치(MarkContainer) 생성 | `MarkContainer.cs` |
| `SHTelGen` | `Developer` | 솔렌 하이브(Solen Hive) 텔레포터 생성 | `SHTeleporter.cs` |
| `SignGen` | `Developer` | 월드 기본 표지판(Sign) 일괄 생성 | `SignParser.cs` |
| `TelGen` | `Developer` | 월드 기본 텔레포터 일괄 생성 | `GenTeleporter.cs` |
| `TelGenDelete` | `Developer` | 생성된 기본 텔레포터 일괄 삭제 | `GenTeleporter.cs` |
| `ImportSpawners` | `Developer` | 외부 스포너 데이터 파일 가져오기 | `ImportSpawnersCommand.cs` |

---

### 6. 서버 관리 · 저장 · 네트워크 · 피처 플래그

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `Admin` | `Administrator` | 서버 관리자 통합 Gump 열기 | `AdminGump.cs` |
| `Save` | `Administrator` | 월드 데이터 즉시 저장 | `SaveCommands.cs` |
| `AutoSave` | `Administrator` | 자동 저장 기능 켜기/끄기/확인 | `SaveCommands.cs` |
| `SetSaves` | `Administrator` | 월드 저장 활성화 여부 설정 | `SaveCommands.cs` |
| `SaveFrequency` | `Administrator` | 자동 저장 주기 설정 | `SaveCommands.cs` |
| `ArchiveNow` | `Administrator` | 현재 세이브 데이터 즉시 아카이브(백업) 생성 | `SaveCommands.cs` |
| `ArchiveStatus` | `Administrator` | 백업 아카이브 상태 확인 | `SaveCommands.cs` |
| `PruneArchives` | `Administrator` | 오래된 백업 아카이브 정리 | `SaveCommands.cs` |
| `Restart` | `Administrator` | 서버 재시작 예약/실행 | `AutoRestart.cs` |
| `LoopStats` | `Administrator` | 서버 메인 루프 성능 통계 확인 | `LoopStats.cs` |
| `LanguageStatistics` | `Administrator` | 클라이언트 언어별 접속 통계 확인 | `LanguageStatistics.cs` |
| `ResetLocalization` | `Developer` | 로컬라이제이션(다국어) 리소스 리로드/초기화 | `ResetLocalization.cs` |
| `ResetRng` | `Administrator` | 서버 난수 생성기(RNG) 상태 초기화 | `ResetRng.cs` |
| `PacketLogging` | `BaseCommand` | 타겟 플레이어 패킷 로깅 켜기/끄기 | `NetworkCommands.cs` |
| `GetThrottle` | `Administrator` | 패킷 스로틀(속도 제한) 설정 조회 | `PacketThrottles.cs` |
| `SetThrottle` | `Administrator` | 패킷 스로틀(속도 제한) 설정 변경 | `PacketThrottles.cs` |
| `AdvancedSearch` | `Administrator` | 월드 전체 오브젝트 고급 검색 실행 | `AdvancedSearchCommand.cs` |
| `FeatureFlag` (`FF`) | `Administrator` | 피처 플래그(기능 ON/OFF) 조회·설정 | `FeatureFlagCommands.cs` |
| `FeatureAdmin` | `Administrator` | 피처 플래그 관리 Gump 열기 | `FeatureFlagCommands.cs` |
| `FeatureList` | `GameMaster` | 현재 등록된 피처 플래그 목록 확인 | `FeatureFlagCommands.cs` |
| `BlockGump` | `Administrator` | 특정 Gump 사용 차단 | `FeatureFlagCommands.cs` |
| `UnblockGump` | `Administrator` | 특정 Gump 차단 해제 | `FeatureFlagCommands.cs` |
| `ListGumps` | `GameMaster` | 차단/등록된 Gump 목록 조회 | `FeatureFlagCommands.cs` |
| `BlockItemContainer` | `Administrator` | 특정 컨테이너 아이템 사용 차단 | `FeatureFlagCommands.cs` |
| `UnblockItemContainer` | `Administrator` | 특정 컨테이너 아이템 차단 해제 | `FeatureFlagCommands.cs` |
| `BlockItemEquip` | `Administrator` | 특정 아이템 장착 차단 | `FeatureFlagCommands.cs` |
| `UnblockItemEquip` | `Administrator` | 특정 아이템 장착 차단 해제 | `FeatureFlagCommands.cs` |
| `BlockItemUse` | `Administrator` | 특정 아이템 사용 차단 | `FeatureFlagCommands.cs` |
| `UnblockItemUse` | `Administrator` | 특정 아이템 사용 차단 해제 | `FeatureFlagCommands.cs` |
| `BlockSkill` | `Administrator` | 특정 스킬 사용 차단 | `FeatureFlagCommands.cs` |
| `UnblockSkill` | `Administrator` | 특정 스킬 차단 해제 | `FeatureFlagCommands.cs` |
| `BlockSpell` | `Administrator` | 특정 마법 사용 차단 | `FeatureFlagCommands.cs` |
| `UnblockSpell` | `Administrator` | 특정 마법 차단 해제 | `FeatureFlagCommands.cs` |
| `MovementDebug` | `GameMaster` | 이동 처리 디버그 출력/전환 | `MovementDebugCommands.cs` |
| `MovementStats` | `GameMaster` | 이동 처리 통계 확인 | `MovementDebugCommands.cs` |
| `Path` | `GameMaster` | 이동 경로(Pathfinding) 테스트/시각화 | `MovementPath.cs` |
| `PathDiag` | `Administrator` | 내부 디버그/테스트용 (경로 탐색 진단) | `PathDiag.cs` |
| `PathRecord` | `Administrator` | 경로 캐시 기록 시작/중지 | `PathCacheCommands.cs` |
| `PathBake` | `Administrator` | 경로 캐시 데이터 베이크(생성) | `PathCacheCommands.cs` |
| `PathCacheClear` | `Administrator` | 경로 캐시 메모리 초기화 | `PathCacheCommands.cs` |
| `PathCacheLoad` | `Administrator` | 저장된 경로 캐시 불러오기 | `PathCacheCommands.cs` |
| `PathCacheSave` | `Administrator` | 현재 경로 캐시 파일로 저장 | `PathCacheCommands.cs` |
| `PathCacheStats` | `Administrator` | 경로 캐시 적중률 및 통계 확인 | `PathCacheCommands.cs` |
| `vli` | `GameMaster` | 내부 디버그/테스트용 (`DuelContext.cs` 관련) | `DuelContext.cs` |

---

### 7. uo-offline 전용: 봇 관리 · 패널 · AI · 경제 · 테스트

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `GmPanel` (`BotPanel`) | `GameMaster` | GM 및 봇 통합 관리 패널 Gump 열기 | `BotPanelCommand.cs` |
| `SpawnBot` | `GameMaster` | 현재 위치에 플레이어 봇 생성 | `SpawnBotCommand.cs` |
| `SpawnTestBot` | `GameMaster` | 테스트용 플레이어 봇 생성 | `PlayerBot.cs` |
| `GenerateBots` | `Administrator` | 서버에 봇 일괄 자동 생성 | `GenerateBotsCommand.cs` |
| `GeneratePKs` | `Administrator` | PK 성향 봇 일괄 생성 | `GeneratePKsCommand.cs` |
| `GenerateCustomSpawners` | `Administrator` | `uo-offline` 커스텀 봇 스포너 일괄 생성 | `GenerateCustomSpawnersCommand.cs` |
| `ClearBots` | `GameMaster` | 활성화된 플레이어 봇 일괄 제거 | `PlayerBot.cs` |
| `ClearSpawners` | `GameMaster` | 커스텀/봇 스포너 일괄 제거 | `ClearSpawnersCommand.cs` |
| `DedupeSpawners` | `Administrator` | 중복 배치된 스포너 정리 | `SpawnerDedupe.cs` |
| `FixDungeonSpawns` | `Administrator` | 던전 스폰 위치/설정 오류 보정 | `DungeonSpawnFix.cs` |
| `SetBotPopulation` | `Administrator` | 월드 목표 봇 인구 수 설정 | `SetBotPopulationCommand.cs` |
| `SetBehavior` | `GameMaster` | 타겟 봇의 행동 패턴(Behavior) 변경 | `PlayerBot.cs` |
| `SetLifecycle` | `GameMaster` | 봇 라이프사이클(활동 주기) 상태 설정 | `SetLifecycleCommand.cs` |
| `LifecycleStatus` | `GameMaster` | 봇 라이프사이클 현황 조회 | `SetLifecycleCommand.cs` |
| `ForceLifecycleTick` | `GameMaster` | 봇 라이프사이클 틱(Tick) 강제 1회 실행 | `ForceLifecycleTickCommand.cs` |
| `SetBotVerbose` | `GameMaster` | 봇 상세 디버그 로그 출력 여부 설정 | `BotDiagnosticCommands.cs` |
| `BotInfo` | `GameMaster` | 타겟/지정 봇의 상세 정보 조회 | `BotInfoCommand.cs` |
| `BotGoals` | `GameMaster` | 봇의 현재 목표(Goal) 상태 진단 | `BotDiagnosticCommands.cs` |
| `BotSessions` | `GameMaster` | 봇 접속 세션 관리자 정보 조회 | `BotSessionManager.cs` |
| `BotWhere` | `GameMaster` | 봇의 현재 좌표 및 위치 확인 | `BotWhereCommand.cs` |
| `BotGoto` | `GameMaster` | 지정한 봇이 있는 위치로 순간이동 | `BotWhereCommand.cs` |
| `BotHomes` | `GameMaster` | 봇 주거지(Home) 목록/현황 조회 | `BotHomes.cs` |
| `BotHouses` | `GameMaster` | 봇 하우징(House) 소유 현황 조회/관리 | `BotHousing.cs` |
| `BotGuilds` | `GameMaster` | 봇 길드 현황 조회 및 관리 | `BotGuilds.cs` |
| `BotParties` | `GameMaster` | 봇 파티 구성 및 현황 조회 | `BotPartySystem.cs` |
| `BotFactions` | `GameMaster` | 봇 팩션 전쟁(Faction War) 현황 조회 | `BotFactionWar.cs` |
| `BotDuel` | `GameMaster` | 봇 결투(Duel) 시스템 제어/조회 | `BotDuelSystem.cs` |
| `BotTrade` | `GameMaster` | 봇 경제/거래(Trade) 현황 조회 | `BotEconomy.cs` |
| `BotShop` | `GameMaster` | 봇 상점 이용/운영 현황 조회 | `BotShop.cs` |
| `BotBuy` | `GameMaster` | 봇 구매 제안(Buy Offer) 테스트/조회 | `BotBuyOffer.cs` |
| `BotTame` | `GameMaster` | 봇 테이밍(Taming) 시스템 조회/제어 | `BotTaming.cs` |
| `BotThunt` | `GameMaster` | 봇 보물찾기(Treasure Hunt) 현황 조회 | `BotTreasureHunts.cs` |
| `BotSos` | `GameMaster` | 봇 해상 이벤트(SOS) 현황 조회 | `BotSeaEvents.cs` |
| `BotDanger` | `GameMaster` | 봇 위험 지역 맵(Danger Map) 조회 | `BotDangerMap.cs` |
| `Regulars` | `GameMaster` | 단골(Regulars) 봇 목록/현황 조회 | `BotRegulars.cs` |
| `OllamaChat` | `GameMaster` | Ollama AI 봇 대화 테스트 및 제어 | `BotOllamaChat.cs` |
| `BotSpawnerHere` | `GameMaster` | 현재 위치에 봇 스포너 생성/확인 | `BotSpawnerHereCommand.cs` |
| `ExportBotSpawners` | `GameMaster` | 봇 스포너 배치 데이터를 파일로 내보내기 | `ExportBotSpawnersCommand.cs` |
| `LiveMap` | `GameMaster` | 실시간 월드/봇 위치 스냅샷(LiveMap) 생성·조회 | `LiveMapSnapshot.cs` |
| `SurveyShopFloors` | `Administrator` | 상점 바닥(Floor) 좌표 조사 및 수집 | `ShopFloorSurvey.cs` |
| `CombatDebug` | `GameMaster` | 내부 디버그/테스트용 (봇 전투 디버그) | `CombatDebugCommand.cs` |
| `TestBank` | `GameMaster` | 내부 디버그/테스트용 (봇 은행 이용 테스트) | `BotBankTest.cs` |
| `TestGray` | `GameMaster` | 내부 디버그/테스트용 (봇 그레이/범죄자 판정 테스트) | `BotGrayTest.cs` |
| `TestGuild` | `GameMaster` | 내부 디버그/테스트용 (봇 길드 기능 테스트) | `BotGuildTest.cs` |
| `TestMurders` | `GameMaster` | 내부 디버그/테스트용 (봇 살인/머더러 테스트) | `BotMurderTest.cs` |
| `TestThief` | `GameMaster` | 내부 디버그/테스트용 (봇 도둑질 테스트) | `BotThiefTest.cs` |

---

### 8. uo-offline 전용: 내비게이션 · 존 · 웨이포인트 · HPA · 필드 디버그

| 명령어 (별칭) | 권한 | 설명 | 소스 파일 |
| :--- | :--- | :--- | :--- |
| `zones` | `GameMaster` | 등록된 내비게이션 존(Zone) 목록 조회 | `ZoneRegistry.cs` |
| `zonelinks` | `GameMaster` | 존 간 연결(Link) 정보 조회 | `ZoneRegistry.cs` |
| `zonenav` | `GameMaster` | 존 기반 내비게이션 경로 탐색 실행/확인 | `ZoneNav.cs` |
| `ReloadZones` | `GameMaster` | 존(Zone) 데이터 다시 불러오기 | `ZoneRegistry.cs` |
| `NavShow` | `GameMaster` | 존 내비게이션 경로 인게임 시각화 켜기 | `ZoneNavView.cs` |
| `NavHide` | `GameMaster` | 존 내비게이션 경로 인게임 시각화 끄기 | `ZoneNavView.cs` |
| `NavPath` | `GameMaster` | 지정 구간의 존 내비게이션 경로 미리보기 | `ZoneNavView.cs` |
| `AuditNav` | `GameMaster` | 내비게이션 데이터 무결성 감사(Audit) | `AuditNavCommand.cs` |
| `AuditPads` | `GameMaster` | 봇 텔레포트/이동 패드(Pad) 감사 | `BotPadAudit.cs` |
| `MapPads` | `GameMaster` | 맵 내 텔레포트/이동 패드 탐색 및 매핑 | `BotPadDiscovery.cs` |
| `auditedges` | `GameMaster` | 내비게이션 엣지(Edge) 연결 상태 감사 | `AuditEdgesCommand.cs` |
| `buildhpa` | `Administrator` | HPA*(계층적 경로 탐색) 그래프 빌드 | `HpaCommands.cs` |
| `hpacomponents` | `GameMaster` | HPA 컴포넌트 연결 정보 조회 | `HpaComponentsCommand.cs` |
| `hpaedges` | `GameMaster` | HPA 엣지 정보 조회 | `HpaEdgesCommand.cs` |
| `hpainfo` | `GameMaster` | HPA 그래프 전체 상태/통계 확인 | `HpaCommands.cs` |
| `testroute` | `GameMaster` | 내부 디버그/테스트용 (HPA 경로 탐색 테스트) | `HpaCommands.cs` |
| `MarkSpot` | `GameMaster` | 현재 위치에 내비게이션 스팟(Spot) 마킹 | `MarkSpotCommand.cs` |
| `MarkSpotShow` | `GameMaster` | 마킹된 스팟 인게임 시각화 표시 | `MarkSpotCommand.cs` |
| `MarkSpotClear` | `GameMaster` | 마킹된 스팟 시각화/목록 초기화 | `MarkSpotCommand.cs` |
| `delspot` | `GameMaster` | 지정한 스팟(Spot) 삭제 | `DelSpotCommand.cs` |
| `MarkWay` | `GameMaster` | 현재 위치에 웨이포인트(Way) 마킹 | `MarkWayCommand.cs` |
| `MarkWayShow` | `GameMaster` | 마킹된 웨이포인트 인게임 시각화 표시 | `MarkWayCommand.cs` |
| `MarkWayClear` | `GameMaster` | 마킹된 웨이포인트 시각화/목록 초기화 | `MarkWayCommand.cs` |
| `delway` | `GameMaster` | 지정한 웨이포인트(Way) 삭제 | `DelWayCommand.cs` |
| `RecordWaypoints` | `GameMaster` | 이동 경로를 따라 웨이포인트 자동 기록 | `RecordWaypointsCommand.cs` |
| `recordway` | `GameMaster` | 개별 웨이포인트 기록 | `RecordWayCommand.cs` |
| `ReloadWaypoints` | `GameMaster` | 웨이포인트 데이터 다시 불러오기 | `ReloadWaypointsCommand.cs` |
| `resyncwaypoints` | `GameMaster` | 웨이포인트 연결 상태 재동기화 | `ResyncWaypointsCommand.cs` |
| `showways` | `GameMaster` | 인게임 웨이포인트 시각화 표시 | `WaypointView.cs` |
| `hideways` | `GameMaster` | 인게임 웨이포인트 시각화 숨기기 | `WaypointView.cs` |
| `destaudit` | `GameMaster` | 목적지(Destination) 데이터 감사 | `DestinationToolsCommand.cs` |
| `exportdestinations` | `GameMaster` | 목적지 데이터를 파일로 내보내기 | `DestinationToolsCommand.cs` |
| `fixdestinations` | `Administrator` | 목적지 좌표/데이터 오류 자동 보정 | `FixDestinationsCommand.cs` |
| `ReloadDestinations` | `GameMaster` | 목적지 데이터 다시 불러오기 | `ReloadDestinationsCommand.cs` |
| `exportforges` | `GameMaster` | 월드 내 모루/대장간(Forge) 위치 데이터 내보내기 | `ForgeStationCommand.cs` |
| `fieldinfo` | `GameMaster` | 내비게이션 필드(Field) 정보 조회 | `FieldCommands.cs` |
| `fielddebug` | `GameMaster` | 내부 디버그/테스트용 (필드 디버그) | `FieldDebugCommand.cs` |
| `rebuildfields` | `GameMaster` | 내비게이션 필드 데이터 재빌드 | `FieldCommands.cs` |
| `testapproach` | `GameMaster` | 내부 디버그/테스트용 (필드 접근 경로 테스트) | `FieldCommands.cs` |
