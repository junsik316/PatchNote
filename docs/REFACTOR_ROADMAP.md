# PatchNote — 리팩터링 로드맵 및 작업 체크리스트

> **기준:** GitHub `master` + 게임 코드 PR #2 (2026-11-28). PR 구현과 Unity 테스트는 분리해서 추적한다  
> **작업 관리:** 항목마다 `- [ ]` / `- [x]`를 사용한다. **코드 반영**과 **Unity 테스트 통과**는 별개 항목으로 기록한다.  
> **상태 해석:** `[x]`는 확인 가능한 코드·씬 반영 또는 직접 확인된 완료 작업만 의미한다. Play Mode·빌드 결과를 확인하지 않은 테스트는 `[ ]`로 남긴다. 티켓 제목에 *부분 진행*이 있더라도 모든 하위 체크를 마쳐야 전체 완료다.

## 작업 우선순위

- **P0:** 플레이 진행 불가, 방·보상 상태 이상, 데이터 무결성
- **P1:** 확장 전에 책임·데이터 구조 정리
- **P2:** UI/UX 및 지형·맵 표현 개선
- **P3:** 카드 밸런스, 적·무기 콘텐츠 확대

## 진행 현황 요약

| ID | 주제 | 확인 상태 | 다음 확인 사항 |
|---|---|---|---|
| R-01 | 구조·프리팹 참조 감사 | 부분 진행 | Inspector 참조 전수 점검 |
| R-02 | Scene Hierarchy 정리 | 부분 진행 | Play Mode 참조 유실 검사 |
| R-09 | 매니저 책임 분리 | 부분 진행 | 실제 호출 관계·수명 주기 검증 |
| R-13 | CardInstance 타입 분리 | 부분 진행 | 순환 참조 직렬화 및 회귀 테스트 |
| R-14 | 카드 상태 소유권·평가·수신 이벤트 | PR #2 제출, 검증 대기 | Unity 컴파일·카드 효과·씬 수명 검사 |
| R-15 | 스크래치형 합성 카드 UI | 코드 반영, 검증 대기 | 레이아웃·드래그 Play Mode 확인 |
| R-16 | 연결 해제 UI | 코드 반영, 검증 대기 | 중간·끝 카드 분리 Play Mode 확인 |
| 그 외 | R-03~R-08, R-10~R-12, R-14, R-17~R-23 | 예정 또는 미검증 | 아래 체크리스트 참고 |

## Phase 0 — 기준선과 버그 재현 (P0)

### R-01 · 현재 구조/호출 관계·프리팹 참조 감사 (부분 진행)
- [x] `GameManager`·`MapManager`·`CardManager`·`CardCombinationManager`·`UIManager`의 현행 주요 진입점 확인.
- [x] 매니저별 기능 소유 관계를 [`ARCHITECTURE.md`](ARCHITECTURE.md)에 정리.
- [ ] 실제 Unity Inspector에서 프리팹·씬 참조 누락을 모두 검사.
- [ ] 이벤트 구독·해제, 생성·파괴 시점, 매니저 수명 주기까지 호출 방향 점검.
- [ ] **완료 기준:** 각 매니저 진입점·데이터 소유·참조 방향을 설명할 수 있고 Missing Reference 0건.

### R-02 · Hierarchy 정리 및 프리팹/씬 참조 확인 (부분 진행)
- [x] `SampleScene`에서 `PersistentSystems/GameManager`, `Managers`, `UIRoot` 상위 구조 적용.
- [x] `Managers` 아래에 `MapManager`·`CardManager`·`CardCombinationManager`·`UIManager` 배치.
- [ ] 최상위 `EnemySpawner` 및 런타임 `Player` 배치·생명주기 정책 확정.
- [ ] 구조 변경 후 모든 UI·씬·프리팹 참조를 Play Mode에서 확인.
- [ ] **완료 기준:** 실행 중 Missing Reference, NullReferenceException 없이 장면 진입·재입장·UI 전환 가능.

### R-03 · 랜덤 방 재현 시드와 디버그 로그
- [ ] 맵 생성 시드와 노드·방 종류를 로그에 남긴다.
- [ ] 지형 생성 결과(플랫폼·문·적 후보 위치)를 재현 가능한 형태로 기록한다.
- [ ] 테스트 실패 시 같은 시드로 다시 생성할 수 있게 한다.
- [ ] **완료 기준:** 실패 시드 1개를 저장해 동일 방·배치를 재현할 수 있음.

## Phase 1 — 진행 안정성 (P0)

### R-04 · 빠른 플레이어 벽 통과 방지
- [ ] 이동 코드의 `transform.position` 직접 변경·Rigidbody2D 조작 위치를 점검한다.
- [ ] `Rigidbody2D` Collision Detection의 `Continuous` 적용을 시험한다.
- [ ] Layer/TilemapCollider2D/CompositeCollider2D 및 콜라이더 두께를 검증한다.
- [ ] 극단적 카드 효과에 대한 `Collider2D.Cast` 예측 검사·계수 상한을 검토한다.
- [ ] **완료 기준:** 기본·1.5배·2배·상한 속도에서 벽 관통 0건, 방 진입 직후 충돌 정상.

### R-05 · 접지·점프 판정 안정화
- [ ] 순간적인 충돌 이벤트에만 의존하는 접지 상태를 제거한다.
- [ ] `FixedUpdate`에서 발 영역 `OverlapBox` 또는 `Collider2D.Cast`로 지면을 확인한다.
- [ ] `coyoteTime`·`jumpBufferTime`(예: 각각 0.1초) 도입 여부를 검토한다.
- [ ] 벽/천장 접촉과 중력 반전 시의 접지 방향 정책을 확정한다.
- [ ] **완료 기준:** 착지·모서리·경사에서 입력 누락이 없고 의도치 않은 무한 점프 불가.

### R-06 · 이동 가능한 플랫폼 배치 보장 (코드 반영·Play Mode 검증 대기)
- [x] 점프 가능성 계산에 기본 달리기·최대 2회 점프·고저 차와 점프 거리 설정을 반영한 코드를 둔다.
- [x] 플랫폼 가장자리·고저 차·너비·플레이어 콜라이더를 고려한 유향 접근 그래프를 만든다.
- [x] 생성 단계에서 출발점·문 연결 및 유효 후보를 보장하는 경로 구성 로직을 둔다. 전체 생성 결과의 별도 도달성 자동 검증은 미완료.
- [x] 실패 시 방 재생성 또는 보조 발판 배치 규칙을 도입한다. -> 생성 시 실패하는 경우가 나오지 않도록 수정
- [ ] **완료 기준:** 기본 달리기·2단 점프를 기준으로 고정 시드 100개 이상에서 모든 필수 출구의 실제 도달을 확인한다.

### R-07 · 방 이동/입장 스폰 양방향 복원 (코드 교체본 제공 · master 적용 대기)
- [ ] 접촉 이동 대신 **열린 문 근처 Space 입력으로만 이동**하도록 구현 파일을 프로젝트에 적용한다. *(교체 파일 제공, Unity 미검증)*
- [ ] 문이 출발 노드·목표 노드를 보유하고 `MapManager.TryTravelThroughDoor`가 이동을 검증하도록 적용한다. *(교체 파일 제공)*
- [ ] `RoomMaker.TryGetDoorArrivalPosition`으로 **직전 방에 연결된 문**의 플랫폼에서 스폰하도록 적용한다. *(교체 파일 제공)*
- [ ] 역방향 연결이 없는 경우 명시적 입구 마커를 제공한다.
- [ ] 이동 쿨다운(기본 0.35초), 진행 중 재입력 차단, Rigidbody2D 속도·달리기·점프 횟수 초기화를 적용한다. *(교체 파일 제공)*
- [ ] **완료 기준:** A↔B 및 A→B→C→B 왕복에서 대응 문 앞에 등장하고, 입력 전 이동하지 않으며 잠긴 문/보스 전환이 정상 작동한다.

### R-08 · 방 상태·보상 중복 방지
- [ ] `RoomData`의 `isGenerated`, `isCleared`, `isRewardClaimed` 역할을 분리한다.
- [ ] 클리어 방 재방문 시 적 생성·보상 지급·문 상태를 복원한다.
- [ ] 시작·보상·보스 노드의 클리어·보상 정책을 각각 확정한다.
- [ ] **완료 기준:** A→B→A→B 왕복에서 적·보상·클리어 이벤트 중복 0건.

**2026-12-02 R-07 작업 메모:** `Door.cs`, `MapManager.cs`, `Playercontroller.cs`, `RoomMaker.cs`의 수정본을 교체용 ZIP으로 제공했다. 사용자의 '코드 수정만 있으면 PR 없이 파일로 제공' 원칙에 따라 **GitHub 코드와 Unity 씬/프리팹은 미변경**이다. 파일 적용 후 Unity에서 컴파일, 한국어 안내 표시, 문 트리거, 양방향 스폰, 기존 적/카드/보스 흐름의 회귀 검증이 필요하다.

**R-07 추가 UI 검증(2026-12-02):** 문이 잠겼거나 열린 상태에서 접촉 중이면 `MapMaker.SetDoorPreviewNode`로 목적지 노드가 강조되고, 문을 벗어나면 원래 강조 상태로 복원되도록 하는 코드 수정안을 제공했다. **코드 미적용 / Play Mode 미검증**.

- [ ] 열린 문·잠긴 문 모두 목적지 노드가 정확히 강조되는지 확인.
- [ ] 여러 문 트리거가 겹칠 때 실제 선택된 가장 가까운 문의 목적지만 강조되는지 확인.
- [ ] 문에서 벗어날 때 강조 해제, 전체 지도 마우스 Hover 복원, 방 이동·스테이지 전환 후 이전 목적지 잔상 제거 확인.

## Phase 2 — 관리자 책임과 지형 (P1/P2)

### R-09 · 매니저 역할 명확화 (부분 진행)
- [x] `GameManager`, `MapManager`, `CardManager`, `CardCombinationManager`, `UIManager`의 역할을 문서에서 매니저 중심으로 정리.
- [x] Unity Scene에서 핵심 매니저를 `Managers` 하위에 그룹화 (`GameManager`는 `PersistentSystems`).
- [ ] `RoomMaker`(생성·렌더링), `RoomEnemySpawner`(적 인스턴스), `PlayerPhysicsEffects`(물리 적용)의 범위를 코드 수준에서 점검.
- [ ] 매니저 간 참조 순환·중복 상태·씬 전환 시 참조 유실을 정리.
- [ ] **완료 기준:** 각 기능의 소유자와 진입점이 유일하고 관련 회귀 테스트가 통과함.

### R-10 · 방 생성 파이프라인 분리
- [ ] `RoomMaker`의 좌표 생성·플랫폼 구조·문 위치·타일 렌더링 단계를 분리한다.
- [ ] 결과를 `RoomData`에 보관하고 재입장 시 동일 결과를 재사용한다.
- [ ] 생성기와 렌더러의 책임 경계를 분리한다.
- [ ] **완료 기준:** 동일 `RoomData`로 재진입하면 지형과 문 위치가 변경되지 않음.

### R-11 · 넓고 두꺼운 2D 블록형 플랫폼
- [ ] 기준점·구간 연결을 이용해 상판과 내부가 있는 지형을 생성한다.
- [ ] 적 순찰 최소 폭, 문 설치 폭, 안전 착지 면적을 정한다.
- [ ] 상단·측면·내부 타일을 구분해 지형 두께를 표현한다.
- [ ] TilemapCollider2D·CompositeCollider2D와의 충돌을 테스트한다.
- [ ] **완료 기준:** 두께 있는 지형이 자연스럽고 이동·순찰에 문제가 없음.

### R-12 · 적 추적 안전성
- [ ] `EnemyController` 등에 전방 지면·낭떠러지 감지를 추가한다.
- [ ] 감지·추적·공격·해제 상태와 지형 탐색 로직을 분리한다.
- [ ] 상하 이동형 적과 플랫폼 고정형 적의 행동 정책을 정한다.
- [ ] **완료 기준:** 기본 적의 의도치 않은 낙하가 없고 추적 종료 후 정상 복귀함.

## Phase 3 — 카드 데이터·UI (P1/P2)

### R-13 · CardInstance 타입/효과 모델 재정의 (부분 진행)
- [x] `CardInstance`를 공통 데이터를 가진 **추상 클래스**로 두고 타입별 파생 클래스로 분리.
- [x] `NumberCardInstance`, `PhysicsCardInstance`, `StatCardInstance`, `SpecialCardInstance`, `TargetCardInstance` 정의.
- [x] `parentCard`·`childCard` 선형 연결과 `CardOption` 기반 규칙 유지.
- [ ] 카드 인스턴스의 고유 ID 필요성·저장/복원·Unity 직렬화 전략 확정 (`SerializeReference` 또는 명시적 저장 DTO 등).
- [ ] 기존 씬/인벤토리·카드 데이터 간 참조 호환성과 Play Mode 검증.
- [ ] **완료 기준:** 새로운 카드 종류 추가 시 기존 타입의 무관한 필드 수정이 거의 필요 없고, 저장·연결이 안정적임.

### R-14 · 카드 수치 평가와 적용 주체 분리
- [x] UI가 직접 수치 계산의 책임을 갖지 않도록 호출 경계를 정리한다.
- [x] `CardEffectEvaluator`가 체인 순서·연산자·대상을 해석하도록 설계·구현한다.
- [x] 플레이어와 적의 기본값으로부터 전체 결과를 재계산하고 적용 책임을 분리한다.
- [ ] 카드 연결·해제·방 이동·적 스폰 시 반영 흐름을 통합한다.->연결 해제 시 호출은 완료됨. 방 이동과 적 스폰은 card effector가 계산하는 것을 함수화시켜 원하는 때에 호출함으로써 흐름 관리
- [ ] **완료 기준:** Unity UI 없이 수치 계산 단위 테스트 가능, 중복 적용 없음.

**PR #2 — 카드 데이터 소유권·효과 이벤트 분리 (2026-11-28 병합, Unity 검증 항목 별도)**
- [x] `CardManager`가 유일한 `CardInstance` 목록을 소유하도록 코드 이전(PR #2).
- [x] `UIManager`/`InventoryUI`가 목록을 조회하고 `CardManager`에 조합 요청하도록 코드 이전(PR #2).
- [x] `CardCombinationManager`는 유지하고 외부 호출을 `CardManager.TryConnect`/`Disconnect`로 집중(PR #2).
- [x] `CardEffectEvaluator`에 선형 카드 체인 순차 연산 분리(PR #2).
- [x] `ICardEffectReceiver` 등록 시 기존 카드 상태를 한 번 적용하도록 코드 추가(PR #2).
- [x] `PlayerPhysicsEffects`에서 카드 체인 파싱을 제거하고 기본·최종 수치를 소유하도록 분리(PR #2).
- [x] `CardManager`의 씬 전환 중 런타임 목록 유지 코드 추가(PR #2).
- [x] 동일 속성을 바꾸는 여러 루트를 인벤토리 순서대로 순차 계산하도록 구현(PR #2).
- [x] **PR #2 Merge 여부 확인 및 Unity 6000.4.0f1 컴파일 테스트.**
- [ ] 카드 획득·연결·해제 시 수신자와 인벤토리 UI 갱신 검사.
- [ ] 플레이어 재생성·씬 재로드에서 구독 초기화, 중복 매니저, Inspector 참조 검사.
- [x] `A→B→C` 분리, 여러 동일 속성 체인의 순서 및 화면 일치 검사.
- [ ] 적 수신자 구현과 Target 카드 실제 생성·적용 정책 확정.
- [ ] 별도 저장 파일의 카드 ID·연결 ID·적용 순서 저장·복원 구현(게임 재실행 보존).
- [ ] **완료 기준:** 코드 검증 후 Play Mode에서 기본 수치 오염·중복 적용·카드 손실 없음.

### R-15 · 스크래치형 합성 카드 시각화 (코드 반영·검증 대기)
- [x] 기존 `CardInstance` 체인을 읽어 합성 카드 블록 묶음을 그리는 `CombinedCardUI` 구조 반영.
- [x] `ScratchBlockGraphic`으로 연결 홈·돌기 렌더링 기능 추가.
- [x] `CombinedBlockUI`에서 파생 타입에 따른 카드명·연산 기호·블록 색상 표시 코드 반영.
- [ ] 실제 Unity에서 `GravityScale → ×2 → +3`이 순서대로 한 묶음으로 표시되는지 확인.
- [ ] 블록 높이·홈 연결·인벤토리 스크롤/레이아웃·드래그 영역을 테스트하고 필요 시 수정.
- [ ] **완료 기준:** 카드 순서가 명확하고, 단일 카드와 합성 카드 모두 정상 드래그 가능.

**PR #3 — 합성 카드 프리팹 Hierarchy 단순화 (2026-11-28 병합 · Unity 검증 대기)**

- [x] `CombinedCardUI`에서 카드 블록이 루트의 직접 자식이 되도록 렌더링 코드 변경(PR #3).
- [x] `CombinedBlock.prefab`의 오래된 `ChildSlot`·`Header`·중첩 `Canvas`·`BackGround` 제거(PR #3).
- [x] `CombinedCard.prefab`의 `BlockContainer`·루트 레이아웃 컴포넌트 제거(PR #3).
- [x] 합성 블록 아이콘·이름·해제 버튼을 단순한 직접 자식 구조로 정리(PR #3).
- [x] 프리팹 내부 fileID 및 RectTransform 부모 참조 정적 검사.
- [ ] **병합된 PR #3의 Unity 컴파일/프리팹 Missing Reference 여부 검증.**
- [ ] 여러 카드의 커넥터 겹침·색상·아이콘·텍스트 출력 검증.
- [x] 카드 B/C 분리 버튼 클릭, 전체 카드 드래그·드롭 및 UI 재생성 확인.
- [ ] 새 카드 획득 및 인벤토리 재개방 때 화면 정렬 확인.
- [ ] **완료 기준:** UI 계층은 단순화되고 기존 합성/해제 동작과 시각화가 모두 유지된다.

### R-16 · 카드 연결 해제 버튼 오류 수정 (코드 반영·검증 대기)
- [x] `CombinedBlockUI`의 해제 버튼 콜백 및 `InventoryUI.DisconnectCard()` 호출 코드 반영.
- [x] 연결·해제 후 효과 재계산 및 UI 갱신 경로를 코드에 반영.
- [x] `A → B → C`에서 B 분리 → `A`, `B → C` 두 묶음 표시 확인.
- [x] `A → B → C`에서 C 분리 → `A → B`, `C` 두 묶음 표시 확인.
- [ ] CanvasGroup, GraphicRaycaster, 중첩된 블록의 버튼 클릭·드래그·새로고침 충돌 검사.
- [ ] **완료 기준:** 해제 직후 표시·조작·물리 계수가 모두 맞고 예외 없음.

### R-17 · 물리 적용 주체 카드
- [ ] `Target → Physics → Number` 등의 조합을 허용할 정책과 연결 규칙을 확정한다.
- [ ] 주체 카드 부재 시 적용 범위(기획상 World 기본값 등)를 정하고 코드에 반영한다.
- [ ] `PhysicsCardInstance` 루트만 계산한다는 현재 가정을 제거한다.
- [ ] 적 개별 기본 물리 값 저장과 적용 대상을 분리한다.
- [ ] **완료 기준:** `EnemyTarget → GravityScale → ×2`가 적에만 영향을 주고 타 대상에는 누적되지 않음.

### R-18 · 미구현 카드 효과 추가
- [ ] Stat/Physics/Special 카드별 현재 정의·미구현 효과를 목록화한다. 특수 카드의 '더블 점프'는 **기본 점프 해금이 아닌 추가 점프 횟수**로 재정의한다.
- [ ] 적용 대상·중첩·유효 범위·클램프·UI 표현 규칙을 정한다.
- [ ] 효과별 생성·합성·적용·해제 테스트를 추가한다.
- [ ] **완료 기준:** 지원하는 카드 타입마다 정상/예외 테스트 통과.

## Phase 4 — 미니맵·UI 경험 (P2)

### R-19 · 미니맵 확대/축소
- [ ] 휠·줌 버튼 등의 입력과 확대·축소 범위를 정의한다.
- [ ] 확대 중심(플레이어 또는 커서)과 원위치 복귀 기능을 만든다.
- [ ] **완료 기준:** 연속 확대·축소·리셋 후 노드 위치 드리프트 없음.

### R-20 · 노드 Hover 경로 강조
- [ ] `MapTree.Node.connections`와 맵 Edge UI의 연결 관계를 매핑한다.
- [ ] 해당 노드에 연결된 간선만 강조하고 커서 이탈 시 복원한다.
- [ ] GraphicRaycaster·Raycast Target·UI 이벤트 중복을 확인한다.
- [ ] **완료 기준:** Hover 출입을 반복해도 올바른 간선만 강조됨.

### R-21 · 문 이동 목적지 안내
- [ ] 문 주변에 `이동: {nodeType} — Space` 같은 프롬프트를 표시한다.
- [ ] 점프 Space와 문 입력이 충돌하지 않도록 우선순위를 정한다.
- [ ] 카드 선택·인벤토리·일시정지 중 이동 입력을 차단한다.
- [ ] **완료 기준:** 문 접근 시 목적지가 보이고 명시적 상호작용 전에는 이동하지 않음.

## Phase 5 — 콘텐츠와 밸런스 (P3)

### R-22 · 숫자 카드 보상 희귀도 조정
- [ ] 약 ×2는 강한 보상, ×1.5 이하는 일반 보상 후보라는 기존 플레이 체감을 데이터로 재검증한다.
- [ ] 속성·연산자(예: 중력 ×0.5)에 따른 체감 차이를 별도 기록한다.
- [ ] common/hard/elite/reward/boss 풀별 가중치와 수치 범위를 조정한다.
- [ ] **완료 기준:** 카드 풀별 분포와 체감 성능 기록이 있고 극단적인 성능 폭주가 없음.

### R-23 · 적 종류 추가
- [ ] 공통 적 생존·상태·공격 계약을 먼저 정한다.
- [ ] 빠른 적·고정형·점프형 등의 행동 차이를 설계한다.
- [ ] 신규 적 추가 시 기존 맵·지형 관리 코드를 수정할 필요가 없는지 확인한다.
- [ ] **완료 기준:** 새 적 타입이 기존 방 스폰 시스템에 독립적으로 등록·동작함.

## Phase 6 — 이동·방 생성 후속 개선 (2026-12-02)

### R-24 · 방 크기를 면적·종횡비의 분포 경향으로 전환
- [x] 방 종류별 **분포 경향**과 공통 가능한 크기라는 기획 원칙 결정.
- [ ] `ChooseRoomSize`의 종류별 가로/세로 범위를 면적·종횡비 샘플링으로 교체한다.
- [ ] 연결 문·적 스폰·착지·몸체 공간으로 필수 최소 크기를 먼저 산정한다.
- [ ] 물리적 최대 크기와 필수 콘텐츠 요구량이 충돌할 때 명시적 정책을 적용한다.
- [ ] **완료 기준:** 다양한 크기의 방이 유형별 경향을 유지하고 모든 필수 콘텐츠를 수용한다.

### R-25 · 소수의 추가 발판과 노이즈 도트 지형
- [x] 기존 `RoomMaker`에 추가 플랫폼 개수 제한 및 남은 공간 기반 배치 로직 반영.
- [x] 플랫폼 사각형 간격 제한, 긴 점프 후보 우대, 저주파 Perlin 분포 점수 반영.
- [x] 상단을 보존하고 측면·아랫면을 내부로 깎는 노이즈 지형 및 발판별 시드 반영.
- [ ] 과밀도·장거리 점프 체감·실제 타일 콜라이더·방 재진입을 Play Mode에서 검증한다.
- [ ] **완료 기준:** 필수 점프가 방해받지 않고 추가 발판이 불필요하게 밀집하지 않는다.

### R-26 · 기본 달리기·2단 점프와 점프 횟수 카드
- [x] 달리기 2배속과 기본 2회 점프를 플레이어/방 생성 코드에 반영.
- [x] 카드 적용 전 기본 물리 프로필로 방의 점프 궤적을 검사하는 코드 반영.
- [x] `MaxJumpCount` 및 `SetBonusJumpCount` 진입점 준비.
- [ ] 점프 횟수 증가 특수 카드의 획득·중첩·해제에 따른 총 보너스 계산 연결.
- [ ] 달리기 중 이륙, 공중 두 번째 점프, 천장·벽 충돌, 카드 해제 후 복귀를 실제 테스트한다.
- [ ] **완료 기준:** 기본 능력으로 진행 가능하고 추가 점프 카드는 선택적 이동 능력을 확장한다.

### R-27 · 필수 콘텐츠 용량을 먼저 확보하는 방 생성
- [ ] 출입문 수·적의 수와 크기·발판 착지 구역에 따라 선예약 공간을 계산한다.
- [ ] 경로 생성 실패를 방 높이 축소나 문·적 삭제로 조용히 숨기지 않도록 한다.
- [ ] 실제 적 스폰 규칙과 `RoomMaker` 플랫폼 용량의 일치 여부를 검증한다.
- [ ] **완료 기준:** 작은 방이나 많은 문·적 조합에서도 생성 실패가 명시적으로 처리되고 진행 불능이 없다.

### R-28 · 문서 책임 분리
- [x] `GAME_DESIGN.md`에는 플레이 경험·콘텐츠 규칙만 유지한다.
- [x] 방 생성·플레이어 이동의 기술 명세를 별도 문서에 정리한다.
- [x] 구현/Unity 검증 여부를 로드맵과 기술 문서에서 구분한다.

## 필수 회귀 테스트

- [ ] PR #3의 합성 카드 블록 형제 계층·해제 버튼 Raycast·드래그 우선순위 점검.

- [ ] PR #2 컴파일 및 Scene Inspector 참조 경고 0건.
- [ ] 카드 획득 시 `CardManager.Inventory` 갱신, 인벤토리 UI 즉시 반영.
- [ ] 효과 수신자 등록 시 현재 체인 상태로 단 한 번 초기화.
- [ ] 동일 속성 카드 체인 `×2`, `+3`의 순서가 UI와 실제 결과에 동일하게 반영.
- [ ] 씬 전환·플레이어 재생성 뒤에도 카드 보유·연결 관계 보존.
- [ ] `CardManager` 중복 생성/파괴 시 기존 상태 손실 없음.
- [ ] 저장 파일 복원은 별도 구현되기 전까지 지원하지 않음을 확인.

> 테스트한 사람·날짜·Unity 버전·사용한 씬과 결과를 PR이나 커밋 설명, 또는 테스트 로그에 남긴다. 검증 전에는 체크하지 않는다.

- [ ] 기본·1.5배·2배·상한 이동 속도에서 벽 관통 0건.
- [ ] 착지 직전·순간·모서리 점프 입력이 정상적으로 처리됨.
- [ ] 고정 시드 100개 이상에서 기본 **달리기·2단 점프**만으로 모든 필수 문에 실제로 도달 가능.
- [ ] 1회 점프와 2회 점프를 구분하여 메인 경로 난이도를 확인.
- [ ] 보조 플랫폼의 실제 경계 간 간격, 노이즈 배치, 상판 보호 및 노이즈 시드 재입장 일치 확인.
- [ ] 문/적 스폰 요구량이 큰 방 및 방 크기 분포의 극단값에서 정상 생성되는지 확인(분포 구현 후).
- [ ] 추가 점프 횟수 카드 연결/해제 시 기본 2회로 정확하게 복귀하는지 확인(카드 연동 구현 후).
- [ ] 문에 닿아도 이동하지 않고, **열린 문 앞 Space**에만 반응하며 잠긴 문에서는 점프할 수 있음.
- [ ] A ↔ B 및 A → B → C → B 왕복에서 이전 방으로 연결되는 문 앞에 등장함.
- [ ] 클리어된 방 재입장 시 적·보상·클리어 이벤트 중복 없음.
- [ ] `A → B → C` 중간·끝 카드 해제 후 화면·데이터가 일치함.
- [ ] 합성 카드 드래그 중/이후 UI 갱신 시 예외 없음.
- [ ] Target 카드 적용 시 World·Player·Enemy 적용 범위가 분리됨.
- [ ] 미니맵 줌 인/아웃/리셋 및 연결 간선 Hover 강조가 정상임.
- [ ] 적이 기본 지형에서 의도치 않게 낙하하지 않음.

## 작업 완료 기록 양식

**신규 코드 정책:** `FindObjectOfType` 계열 자동 탐색 대신 Inspector 참조 또는 생성 시 의존성 전달을 이용한다.


```md
### R-XX · 작업명
- [x] 코드/씬 수정
- [ ] Unity Play Mode 테스트
- [ ] 관련 문서 반영
- 검증 환경: Unity 버전 / Scene / 테스트 방법
- 관련 커밋: <SHA>
```

### 커밋 메시지 규칙

**형식:** `[작업 종류] 세부 내용`  
예시: `[Update Docs] 리팩터링 체크리스트 및 매니저 구조 문서 정리`

- `[Add Script]` : 새 스크립트 추가
- `[Fix Bug]` : 실제 오류 수정
- `[Refactor Script]` : 기능 의도를 유지한 코드 구조 정리
- `[Amend Scene]` : 씬·Hierarchy·프리팹 참조 수정
- `[Update Docs]` : 설계·기획·진행 문서 갱신
- `[Add Feature]` : 신규 기능 구현
- `[Modify Function]`:기존 기능 수정

**작업 방식:** 문서는 `master`에 직접 반영한다. 코드만 수정할 때는 검토 가능한 코드/파일을 제공하고 Unity 씬·프리팹 변경이 필요할 때 PR을 연다. 테스트되지 않은 기능은 완료 처리하지 않는다.

## 참고 — Unity 공식 문서

- [CollisionDetectionMode2D.Continuous](https://docs.unity3d.com/jp/current/ScriptReference/CollisionDetectionMode2D.Continuous.html)
- [Physics2D.OverlapBox](https://docs.unity3d.com/ja/current/ScriptReference/Physics2D.OverlapBox.html)
- [Tilemap Collider 2D & Composite Collider 2D](https://docs.unity3d.com/kr/6000.0/Manual/tilemaps/work-with-tilemaps/tilemap-collider-2d.html)

## 방 생성·보스 진행 마일스톤 (2026-12-01)

상세 설계와 검수 조건은 [절차적 방 생성·스테이지 전환](ROOM_GENERATION_DESIGN.md) 참조.

- **PR #5 (2026-12-01 병합):** 노드별 가변 크기, 계단/지그재그/갈림길 생성 프로필, 기본 능력 기준 필수 경로, 두꺼운 보조 플랫폼, 방 재방문 복원, 보스 무플랫폼/무문 전투장과 처치 후 새 맵 생성. 병합 자체는 Unity 검증 완료가 아니다.
- **Editor 확인:** 플랫폼 충돌과 점프 실제 도달, 모든 문 노드 도달, 일반/보스 적 스폰, 보스 처치/새 맵/인벤토리 지속, 씬 기본 참조.
- **후속:** 히든·보너스 맵, 고정 시드 대량 재현, 보스 고유 콘텐츠, 정밀한 Rigidbody2D 점프·충돌 검증, 방 크기의 면적·종횡비 분포 전환.

## 2026-12-03 · 기본 검 공격 구현 (Draft PR · 검증 대기)

- [x] `SwordAttack.cs` 신규 작성: 왼쪽 클릭, 전방 근접 사각형 공격, 쿨다운, 한 공격 내 동일 적 중복 판정 제거.
- [x] 플레이어 입력 에셋에 `Attack` 액션과 마우스 왼쪽 버튼 바인딩 추가.
- [x] 플레이어 프리팹에 검 공격 컴포넌트 연결(코드와 스크립트 GUID 유지).
- [x] `EnemyLife`에 체력/피해 처리 추가, 사망 시 기존 `RoomEnemySpawner` 알림과 방 클리어 흐름 유지.
- [x] 공격 시 `StatType.AttackPower` 카드 조합 수치 계산 연결.
- [x] 임시 베기 궤적 `LineRenderer` 출력(정식 검 애니메이션/효과음은 후속).
- [x] `GAME_DESIGN.md`에서 검을 기본 무기로 확정하고 활·창·철퇴를 보상 구현 시기로 분리.
- [ ] Unity 컴파일과 입력 바인딩, `PlayerInput` 이벤트 구독이 실제로 동작하는지 확인.
- [ ] 적의 여러 콜라이더가 한 번의 휘두름으로 중복 피해를 받지 않는지 확인.
- [ ] 적 체력 30/검 공격력 10으로 세 번 공격하면 죽고, 마지막 적 사망 때 문이 열리며 카드 보상이 한 번만 나오는지 확인.
- [ ] 플레이어, 문, 지형을 검이 때리지 않고 벽 뒤의 적도 맞지 않는지 검증.
- [ ] `AttackPower → ×2 → +3` 효과와 카드 해제 결과가 정확한지 확인.
- [ ] 인벤토리·카드 보상 화면의 일시정지 중 공격되지 않는지 확인.
- [ ] 검 베기 이펙트·공격 방향·쿨다운을 화면 해상도와 플레이 중 튜닝.
- [ ] 보스 체력·스테이지 클리어, 재방문·적 복구 회귀 테스트.

**후속:** 활·창·철퇴 및 무기 보상/교체, 적 방어력 연산, 전용 검 애니메이션과 공격 피드백은 별도 구현한다. 검 공격의 완료 여부는 Unity Play Mode 검증 뒤 결정한다.
## 2026-12-02 플레이어 이동 안정화 PR (Unity 검증 전)

- [x] 두 번째 점프에서 이전 상승 속도를 누적하지 않는 목표 수직 속도 설정 코드 작성.
- [x] `RoomMaker` 2단 점프 궤적을 속도 리셋 모델로 변경.
- [x] 복수 콜라이더 접촉 법선과 짧은 하향 Cast를 사용한 접지 확인 코드 작성.
- [x] 짧은 모서리의 윗면 높이·충돌 공간 확인 후 제한적인 보조 이동 코드 작성.
- [x] 점프 버퍼(0.10초), 코요테 시간(0.09초), 방 이동 시 입력 초기화 코드 작성.
- [x] 문 이동 및 미니맵 목적지 강조 기능과의 호환 코드 유지.
- [ ] Unity 컴파일 및 Play Mode 정상 작동 확인.
- [ ] 연속 2단 점프, 복수 타일 경계, 지면 이탈, 낙하 후 착지 확인.
- [ ] 짧은 턱만 넘고 1타일 이상의 벽/천장은 통과하지 않는지 검증.
- [ ] 마찰·중력·점프력 카드와 문 왕복·미니맵 표시·보스방 진행 회귀 검증.
- [ ] 여러 생성 시드에서 필수 플랫폼 접근 가능 여부 확인.

**코드 구현과 검증은 별도의 단계**이며 Unity 테스트 전에는 완료로 표시하지 않는다.

## 2026-12-03 · 축소된 방의 바닥 높이 동기화 (Draft PR)

- [x] `GenerateNormalPlatforms`에서 요청 높이 대비 실제 줄어든 경우에만 바닥 타일 Y를 계산하도록 코드 작성.
- [x] 시작 발판 윗면 아래에 기본 **2단 점프 안전 상승 거리 − 1타일** 기준으로 바닥을 배치하되, 시작 발판 아래 충돌·머리 공간을 우선 확보.
- [x] `DrawRoomBoundary`의 바닥·측벽 높이를 동기화하고 바닥 아래에 벽을 그리지 않음.
- [x] `IsInsideRoom`에 새 바닥 높이를 반영하고 `RoomData.floorTileY`를 저장·복원.
- [x] `TryFindJump`의 2단 점프 후보가 1단 점프 미도달 높이에서 잘못 탈락하던 조건 수정.
- [ ] Unity 컴파일, 축소된 방의 바닥 위치 및 방 재방문 시 동일 위치 재현.
- [ ] 실제 플레이어로 바닥에서 시작 발판까지 기본 2단 점프로 복귀 가능하며 발판 밑면·측면에 끼지 않는지 확인.
- [ ] 방 바닥에 내려가도 문/필수 발판까지 접근 가능하고 적 스폰에 문제가 없는지 확인.
- [ ] 보스방/축소되지 않은 일반 방에서 기존 `y=0` 바닥과 정상적인 맵 경계 유지.
- [ ] 고정된 여러 방 시드에서 메인 경로가 생성되고 2단 점프 거리 판정이 정확한지 검증.

**코드 반영 ≠ Unity 검증 완료.** 검증 전에는 Draft PR을 병합하지 않는다.

### 적 프리팹 분리 1차 및 추적형 공격 예고 (Unity 검증 대기)
- 추적형·교란형·중장형 전용 프리팹과 컴포넌트, SampleScene 스폰 참조 변경.
- 기존 EnemyController를 호환 공통 기반으로 유지하며 보스 및 기존 피해/넉백 연계를 보존한다. 교란형·중장형 고유 패턴은 후속 작업.
- 추적형 전방 공격 예고 0.7초, 후딜 0.45초 초기값. 같은 월드 영역으로 판정, 넉백/공중 상태 취소.
- [ ] Unity 컴파일, 프리팹 및 씬 참조, 공격 회피·취소·중복 피해·지형 차단, 사망/방 전환/보스 회귀 검증.

## 혼합형 방 생성 프로토타입 (2026-12-10)

브랜치 hybrid-room-generation: 일반 방의 우측/상단 작업 경계를 확장하고 최종 외접 경계를 계산한다. 메인 경로 양방향 점프를 보호하며, 도달 범위 중첩·노이즈·외부 0.3 가중치로 후보를 샘플링한다. 기존 스폰 규칙을 사전 슬롯으로 기록하고 재방문 복원 및 슬롯 기반 균등 스폰을 연결한다. 방별 구조물 유형 가중치는 코드에 반영하나 현재는 유형 메타데이터뿐이다. 추가 경로 2~3개는 시도 목표이며 실패 시 경고, 완전한 그래프 검증/재시도는 미구현. 문 배치는 기존 규칙 유지. 적 슬롯 폭은 임시 4타일 간격 기준, 실패 시 기존 발판 사용. 실제 건축물/다리/보상 생성, 물리 사물과 파괴 상태, 양방향 전체 그래프 및 대량 시드 검증은 후속 작업. Unity 컴파일 및 Play Mode 미검증. 기존 일반 방 생성 변경이 크므로 draft PR 검토 후 병합한다.

### 구조물 배치 범위 디버그 표시 (2026-12-10)
- RoomMaker가 별도의 런타임 Tilemap에 구조물 유형별 색상 타일을 채운다. 호스트 플랫폼 폭과 임시 높이(Camp 5, Outpost 12, Storage 6, Mineshaft 8, Stronghold 10, Treasury 6)를 사용한다.
- ShowStructureFootprints 기본 true, StructureFootprintOpacity 기본 0.32. 충돌체 없음. 방 전환 시 초기화하고 저장된 structureKind로 재진입 시 복원한다. 새 방 경계 계산에 표시 범위를 포함한다.
- 표시용 범위는 실제 예약 영역이나 건축물 형상이 아니다. 다른 지형과 중첩할 수 있으며, 복합 템플릿/다리/보상/물리 파괴와 Unity 실행 검증은 미완료.


### 발판 단위 진형 이벤트 프로토타입 (2026-12-12)
- EnemyFormation은 발판별 런타임 객체이며 등록 순서의 양방향 인접 체인으로 감지/감지 해제/경직/공중/회복/사망/이탈/역할 변경 이벤트를 큐로 전달한다. 같은 EventId는 구성원당 한 번 처리한다. 실제 통신 거리나 전달 지연은 아직 모델링하지 않는다.
- 발판별 공격 담당은 최대 두 명이다. 중장형과 교란형을 각각 한 명씩 우선 선발하고 빈자리는 가까운 적으로 채운다. 중장형이 안쪽을 맡고 교란형은 도약 사거리로 접근한다. 공격 완료/경직/회복 때도 역할을 유지한다. 사망/이탈 때만 유예 후 새 담당을 선정한다. 포위 담당은 공격하지 않으며 몸체 폭, 최소 간격, 발판 경계, 유형별 속도를 고려해 목표를 좁힌다. 슬롯 부족 시 대기한다. 피격/사망 이벤트 후 포위 축소 유예를 적용한다.
- 기존 추적형 전조 및 후딜, 넉백/공중/착지 회복, 보스 전투 및 방 클리어 흐름 유지. 그룹 밖으로 떨어져 착지한 적은 기존 단독 AI로 돌아간다.
- 현재 플레이어 발판 판정은 위치/높이 근사이며, 슬롯 정렬과 이동 중 일시적 겹침 및 좁은 발판에서의 대기 문제는 Play Mode 검증 필요. 공포/도주, 다중 공격권, 발판 재생성, 전체 적 공격 전조 통일, Unity 컴파일 및 실행 검증은 후속 작업.


### 돌진형 전용 공격 (2026-12-12)
- ChargerController: 고정 방향의 지상 돌진, 0.85초 전조(진행 채우기), 최대 거리 5.2, 속도 9, 후딜 0.7초, 다음 공격 간격 1.8초. 공격 시작 거리 4.8, 피해 12, 넉백 수평 배율 1.25. 기존 프리팹/씬 스폰 참조 유지.
- 전조 범위와 실제 이동 경로를 분리: 벽/단차/낭떠러지까지 경로를 제한하고 매 물리 프레임 재검사. 실제 이동한 영역과 몸체 접촉에 한해 1회 피해 처리; 플레이어 추적 보정 없음. 전조 강직 파괴, 돌진 중 피격 및 공중 상태 취소는 공통 컨트롤러 사용.
- 공통 EnemyController의 중복 IsGrounded 선언 제거, Stunned 회복 이벤트 처리, 돌진형의 일반 진형 이동에도 낭떠러지 확인 적용.
- [ ] Unity 컴파일 및 Play Mode: 예고 범위와 실제 거리, 양 방향 돌진, 회피/강직 파괴/넉백, 단차 및 벽 정지, 한 공격 중 중복 피해 없음, 진형 공격권 및 사망·방 전환 검증. 기존 단일 공격권/슬롯 제약은 그대로 유지.
- 후속: 지형 높이 프로필 및 지형별 적 구성, 이동 가능 구간, 복수 공격권, 유형별 진형. 본 변경에는 지형 생성 변경 없음.


## 2026-12-12 · 그래프 지형 v4~v7 Edit Mode 검증 및 후속 과제

사용자가 제공한 Unity Editor 측정 기록: 1000방 v4 정상 929, v5 914, v6 935, v7 935(각 예외 0). v7 평균 443.11ms, P95 1949.91ms, P99 3625.68ms, 최대 10644.90ms. v6 평균 844.56ms. CollisionParity 100방 불일치 0, 기존 검사 730.02ms, 최적화 검사 450.23ms. 1000방 v6/v7의 집계된 생성 시도 및 후보 탈락 통계도 동일하다. 상세 수치와 최신 파이프라인은 ROOM_GENERATION_DESIGN §25 참조.

- [x] v7 코드 반영 및 사용자 Edit Mode 100/1000 생성 테스트
- [x] 동일 시드 100방 기존/최적화 저장 결과 비교
- [ ] 실제 Play Mode 이동/문 복귀/카드 조합 변경에 따른 이동 검증
- [ ] 물리 템플릿과 중복 후보 제거, 저효율 결과 캐시 독립 비교
- [ ] 바닥 및 보조 지형의 인덱스 수명/임시 배치 롤백
- [ ] ChordedRing/Convergence의 인접 경로 재조정 및 안정성 개선
- [ ] 기본 환경 물리값/현재 주체별 프로필 분리 및 변경 알림(세계 카드의 전역 중력 반영 전)
- [ ] 카드/지형 변경에 대한 런타임 접근성 검증, 필수 경로 보존 정책
- [ ] 별도 전투 예산, 실제 표면 기반 CombatArea, 적 유형/다층 진형/지원 행동

기획상 능력 저하 시의 진행 불능 방지, 세계/적 적용 범위, 극단 물리값 및 선택형 보상 경로는 미정. 테스트 통과는 Unity 실제 물리 및 모든 시드의 보장을 뜻하지 않는다.

### v7.1 물리 계산 재사용 (코드 반영 및 Edit Mode 검증)
- [x] 중복 출발/착지 좌표 제거, 물리 입력 기반 비행 시간/도달 범위/절대 수직 샘플 템플릿, 결과 캐시 기본 비활성화 옵션.
- [x] Compare v7 and motion optimization (100): 불일치 0, 442.25→289.83ms. 1000방 정상 935, fallback 65, error 0, 평균 268.87ms.
- [ ] 참조 경로 직접 비교 및 실제 Play Mode 검증.
- [ ] 세계 카드의 기본 환경값 분리 및 바닥/보조 지형의 증분 인덱싱은 후속 작업.

### 최종 지형 생성 목표 및 v7.2 (2026-12-12)
- [ ] 기존 1000방 테스트 정상 1000/1000, fallback=0, error=0. 기본 물리/필수 연결 검증 유지. 현재 935/1000.
- [x] 보조 지형의 공간 슬라이싱 및 고체/보호 점프 인덱스 재구축, 임시 구조물 역순 롤백 코드 작성.
- [ ] Compare supplementary slicing (100), 1000방 회귀 및 성능 측정. 바닥 단계 인덱싱 별도 검토.
- [ ] 실패 시드별 경로/앵커 재조정 및 ChordedRing/Convergence 우선 개선. 상세 ROOM_GENERATION_DESIGN §27~28.

### v8 지형 무결성 및 실패 분석 (코드 반영, 검증 대기)
- [x] 사용자 v7.2 100/1000 Edit Mode 검증: parity 0, 935/1000 정상, 평균 184.89ms, supplementary 33.89ms.
- [x] job 체크포인트/역순 suffix rollback/유한 복구 예산/실패 분석 및 Library 실패 시드 재생성 코드 작성.
- [ ] Capture v7.2 failure baseline (1000) → Replay v7.2 failure baseline → Run room placement checks (1000). 정상 1000/1000, fallback=0, error=0 목표.
- [ ] 방해 지형 소유자 추적 및 전방 검사/앵커 재배치 등 추가 복구. 실제 플레이 검증 별도.

개발 순서: 지형 무결성 → 적 배치 → CombatArea → 원거리 적 → 대치 진형 이벤트 → 공포 → 건축물 → 플레이어 무기 → 무기별 카드 → 공격 판정/지형 충돌/조작감 패치.

### v8.1 보호 궤적 소유자 복구 (코드 반영, 검증 대기)
- [x] v8 사용자 1000방 정상 980/1000, 20 fallback, 0 error, 결과 캐시 OFF 평균 236.77ms. ChordedRing 실패 9개.
- [x] ChordedRing 보호 arc 소유 Job 추적/다중 소유 집계/롤백 동기화 및 기존 순차 복구 실패 시 소유자 기반 suffix 재탐색.
- [ ] Replay latest failed rooms 또는 Capture/Replay v8 failure baseline으로 20개 실패 개선 확인. Run room placement checks (1000) 전체 회귀 및 시간 측정.
- [ ] 대체 보호 궤적 재탐색, 일반 연결 유형 복구, 공유 앵커 진입점 분배는 후속 필요성 판단. 최종 정상 1000/1000 목표 유지.

### v8.2 연결 가능성 보호 (코드 반영, 검증 대기)
- [x] 사용자 v8.1 replay 2/20 추가 복구, 18 fallback, 0 error. 전체 기준 미확인.
- [x] 원래 v8.1 시도 이후 추가 복구에서 방향별 arc binding, 검증된 대안 pool, 실제 고체와 임시 후보 검사, arc 교체/undo, 앵커 내부 대안, 높은 궤적 우선, soft 난이도, 제한된 예산 차용 및 앵커 새 배치.
- [ ] Replay v8 failure baseline 또는 Capture/Replay v8.1 failure baseline, 전체 1000방 회귀. 복구 횟수/비용/인덱스 및 실제 플레이 검증.
- [ ] 독립적 Hub 포트 할당, 고정 앵커 국소 이동, 전방 검사, 모든 필수 연결의 100% 생성. 추가 지형 및 런타임 카드 물리에서 연결 대안 보호 적용 여부 검토.

### v8.3 앵커 공간 사전 평가 (코드 반영, 검증 대기)
- [x] v8.2 replay 10/18 추가 복구, 남은 8개 중 Convergence 5개. 전체 결과 미확인.
- [x] v8.2 실패 후 동일 후기 시드에서 실제 발판 형상/도달 범위 기반 진입 후보 평가, 가장 제약된 수요 우선 footprint 할당, 연결 차수 기반 국소 앵커 좌표 최적화, 예약/탐색 힌트 반영, 진단/기준선 메뉴.
- [ ] Replay v8.2 failure baseline 및 전체 1000방 회귀(실제 물리/생성 시간/공간 평가 비용).
- [ ] 실제 점프 진입 포트 검증, 전 경로 전방 검사, 실패 후 기존 앵커 국소 이동 및 동적 궤적 예산 관리. 성공 기준 1000/1000 유지.

### v8.4
- [x] 고차수 중심 노드 물리 분할, 필수 평면 목재 교량, 경로/보행 검증 및 진단.
- [ ] v8.3 실패 재생, 전체 1000회 및 실제 타일 충돌/렌더링 확인. 생성 시간 개선은 미검증.

### v8.5
- [x] v8.4 replay 0/5. Improve physical split bridge form selection, 2D allocation, bounded forward evaluation, early split after first failure, retain v8.3 fallback sequence, per-attempt diagnostics.
- [ ] Replay v8.3 baseline early vs late with same settings; compare selected geometry, failed phase, recovery and time. Full 1000 regression and new high-degree samples; validate physical bridge traversal and tile rendering. Targets 1000/1000, mean <=250ms, P99 <=3s, max <=5s are not yet demonstrated.

### v8.6
- [x] Joint physical split and outer-anchor relaxation; bounded uneven distribution; actual collision-aware shortlist preview; pressure-based route order and budget; attempt timings.
- [ ] Unity compile and replay 5 v8.3 failures with and without snapshots. Run 1000-room regression and compare total/anchor/preview/jump timings, success counts and bridge rendering/traversal. No empirical performance gain established yet.

- [x] Consolidate room placement diagnostics: retire v7/v8–v8.2 legacy comparisons and baselines, retain v8.3 replay and current regression, add latest replay without snapshots. Historical JSON and graph seed checks untouched.

### v8.7
- [x] Joint main/trunk entrance preview and reversible seeded route growth, attempt-local verified jump witness reuse, soft inter-route entrance reservations and bounded slack borrowing. Default recovery only; optional initial attempts.
- [ ] Compile in Unity, replay latest 3 and v8.3 original 5 without snapshots, run 1000-room regression; compare entrance reuse and commit timing, verify no lost normal seeds. Extend to initial attempts only after measurements.

### v9 — primary route-space reconstruction
- [x] v9.0 independent primary planner, broad route corridors, movable anchors and intermediate nodes, coarse joint relaxation, exact whole-skeleton preview and bounded edge-directed repair, legacy v8.6 safety net, diagnostics.
- [ ] Unity compilation, replay v8.7 four failures, replay v8.3 five failures, 1000-room and new-seed regression. Measure v9 primary success and its overhead separately.
- [ ] Improve corridor allocation/orientation and per-edge local repair; consider initial compound hubs and ordinary connector insertion in v9 planner only when evidence warrants. Preserve logical graph, difficulty, collision contract.

### V13.1–V13.8 논리 그래프/게임성 설계 마감 (2026-12-17)
- [x] V13.1 영역 우선 preview 개선; V13.2–5 독립 게임성 분배/계획/완충 보호/시작 방 후처리 구현.
- [x] V13.6 방 규모/구성 유형 분리; V13.7 루트별 길이, 공유 중심, 성장 루트 계약; V13.8 루트 기반 전투 배치 및 강도 분포.
- [x] 사용자 Unity Editor CSV: V13.6, V13.7, V13.8 각 8,960/8,960 성공. V13.7→8 동일 그래프, 중심 생략 42→0. 마감 기록에 검증 범위 및 수치.
- [x] 직접 인접 Rest 확보율은 참고 지표로 유지; Terminal 및 낮은 난이도/무적 구간의 기능적 완충은 후속 물리·적 배치에서 검증. V13.8.1 추가 보정은 보류.
- [x] [V13.9 영역과 지형 미리보기](V13_9_TERRAIN.md)에서 높이군, 도달 비용 지도, 발판 생장, 포트, 전체 방 분기·순환 연결 구현.
- [x] 순수 C# 전체 방 280개와 경로 770개 정밀 검사 및 시드 확장 전체 방 1,400개 생성 확인.
- [x] 상대 이동 비용, 발판 수와 밀도 기반 직사각형 분할, V12 방향 목표 기반 포트 조합, 보조 발판 및 대체 배치 구현.
- [ ] Unity에서 0.25 단차 콜라이더 및 Play Mode 이동 재검증. 예약 구획 내부의 동선 다양성과 조작 난이도 조정.
- [ ] 상대적 적 배치, 넉백 및 낙사 지형 검증, 실제 문과 런타임 통합 및 종합 회귀.
- [ ] 생산 정책 튜닝, Hard 누적 난이도와 Elite 국소 난이도 구분, 물리 지름길 및 완충 기능 검증.
- 상세: [V13_GRAPH_DESIGN_RECORD.md](V13_GRAPH_DESIGN_RECORD.md). V13.8은 논리 단계의 기준선이며 전체 런타임 완료를 뜻하지 않는다.

### 창과 망치 플레이 테스트

- 새 런은 검으로 시작한다. 보스를 제외한 첫 두 방을 처음 클리어할 때마다 창, 망치 순서로 자동 획득한다. 재방문은 제외한다. 1/2/3으로 교체한다.
- 창 좌클릭은 기본 공격력의 80%와 출혈을 준다. 출혈은 4초 동안 초당 중첩당 2 피해, 최대 2중첩이며 다시 맞으면 시간을 갱신한다. 우클릭은 방향을 고정해 0.32초 돌진한다. 최대 체력 보정은 1 + min(1.5, 30 / max(1, 최대 체력)), 수평 이동 거리 보정은 4칸까지 1~1.4배다. 한 돌진에서 적마다 한 번만 맞는다.
- 망치 좌클릭은 지상에서 65% 피해와 강한 넉백, 공중에서 착지 시 반경 3칸에 125% 피해와 넉백을 준다. 강타 착지 시 본인 낙하 피해는 35%만 받는다. 모두 임시 수치다.
- Edit Mode에서 PatchNote → Diagnostics → Check reward weapons로 해금과 초기화, 돌진 피해 배율을 검사한다. Play Mode에서는 창 출혈 후 교체, 벽 너머 타격 차단, 강타 착지 및 피격 취소를 확인한다.
