# PatchNote — 프로그램 구조 설계

> **설계 기준:** 2026-12-02 `master` 코드 및 카드 시스템 PR #2·#3(2026-11-28 병합), 방 생성 PR #5(2026-12-01 병합).
> **상태:** GitHub에 반영된 구조와 후속 목표를 함께 설명한다. 병합은 Unity Play Mode 검증 완료를 뜻하지 않는다.
> **원칙:** 기능별 매니저가 외부 진입점을 제공하고, 하위 구성 요소가 세부 작업을 맡는다. 수치의 소유자와 카드 계산기는 분리한다.

## 1. 매니저 중심 책임 구조

| 매니저 | 소유·조정하는 책임 | 하위 구성 요소 / 호출 대상 |
|---|---|---|
| `GameManager` | 최상위 실행 맥락, 플레이어 등록, 매니저 참조 | `MapManager`, `CardManager`, `UIManager`, 플레이어 |
| `MapManager` | 맵 생성, 방 전환, 적·클리어·보상 흐름 | `MapTree`, `RoomData`, `RoomMaker`, `RoomEnemySpawner`, `MapMaker`, `MiniMap`, `Door` |
| `CardManager` | 카드 상태의 유일한 소유, 카드 생성·획득, 연결·해제 진입점, 카드 효과 계산 요청 및 갱신 통보 | `CardCombinationManager`, `CardEffectEvaluator`, `CardPool`, `CardInstance`, `ICardEffectReceiver` |
| `UIManager` | 인벤토리 표시, 카드 선택 화면, 일시정지 및 UI 수명주기 | `InventoryUI`, `CardSelectionUI`, `CombinedCardUI`, `ScratchBlockGraphic` |

`CardCombinationManager`는 **별도 C# 클래스 / Unity 컴포넌트**로 유지하지만, 외부 시스템에서는 `CardManager.TryConnect`와 `CardManager.Disconnect`를 통해 접근한다. 이는 C# 상속 관계가 아니라 **구성(composition)과 위임**이다.

```mermaid
flowchart TB
  GM[GameManager] --> MM[MapManager]
  GM --> CM[CardManager]
  GM --> UM[UIManager]
  MM --> RM[RoomMaker / RoomEnemySpawner / RoomData]
  MM --> CM
  UM --> INV[InventoryUI / CardSelectionUI]
  INV -->|연결·해제 요청| CM
  CM --> COMBO[CardCombinationManager]
  CM --> EVAL[CardEffectEvaluator]
  CM --> STATE[CardInstance 목록과 연결 상태]
  CM -->|갱신 통보| REC[ICardEffectReceiver]
  REC -->|기본 수치 전달·평가 요청| CM
  REC --> PLAYER[PlayerPhysicsEffects / 향후 EnemyStats 등]
```

## 2. CardManager — 카드 데이터와 규칙의 단일 소유자

### 보유 상태

- `CardData`는 ScriptableObject **템플릿**이다. 카드의 개별 연산값이나 연결 상태를 템플릿에 기록하지 않는다.
- `CardInstance`는 **획득한 개별 카드**다. 파생 타입에 연산자, 숫자, 속성, 대상 등이 있고 `parentCard` / `childCard`는 선형 연결을 표현한다.
- `CardManager.inventory : List<CardInstance>`만 보유 카드의 권위 있는 원본이다. UI에서 같은 리스트를 별도로 소유하지 않는다.
- 인벤토리는 **모든 원본 인스턴스**를 유지한다. 합성·분리로 새 원본 카드가 만들어지지 않는다.
- **인벤토리의 루트 순서 = 동일한 대상·속성을 수정하는 여러 카드 체인의 적용 순서**. 한 체인 안에서는 루트에서 자식으로 순차 연산한다. UI 역시 같은 루트 순서를 표시한다.
- `CardManager`는 최종 물리·스탯 수치를 저장하지 않는다. 각 수치의 원본과 최종 적용값은 대상 객체의 컴포넌트가 소유한다.

### 카드 관리 진입점

| 외부 요청 | CardManager의 처리 | 위임 대상 |
|---|---|---|
| 보상 후보 요청 | 방 타입별 카드 풀 선택·인스턴스 생성 | `CardPool`, 파생 `CardInstance` |
| 카드 획득 | 단일 목록 추가, 목록 변경 통지, 효과 갱신 | `InventoryChanged`, 수신자 목록 |
| 카드 연결 | 보유 카드 확인 후 규칙 검사·체인 연결 | `CardCombinationManager.TryConnect` |
| 카드 분리 | 보유 카드 확인 후 체인 연결 해제 | `CardCombinationManager.Disconnect` |
| 최종 값 요청 | 대상·속성·기본값을 입력받고 연결된 연산 적용 | `CardEffectEvaluator.EvaluatePhysics` |
| 수신 객체 등록 | 등록 즉시 현재 카드 상태를 평가·초기화 | `ICardEffectReceiver.RefreshCardEffects` |

## 3. 카드 효과 계산 및 이벤트 수명주기

카드 효과를 받는 컴포넌트는 `ICardEffectReceiver`를 구현한다. 이 인터페이스는 상태 저장소가 아니며, **현재 상태 적용을 위한 공통 계약**이다.

```mermaid
sequenceDiagram
  participant Receiver as PlayerPhysicsEffects
  participant Card as CardManager
  participant Evaluator as CardEffectEvaluator
  Receiver->>Card: RegisterReceiver(this)
  Card->>Receiver: RefreshCardEffects(this)
  Receiver->>Card: GetModifiedPhysicsValue(target, type, baseValue)
  Card->>Evaluator: EvaluatePhysics(inventory, target, type, baseValue)
  Evaluator-->>Receiver: 최종 계산 값
  Note over Receiver: 자신의 Rigidbody2D/이동·점프 값에 적용
  Note over Card: 카드 획득·연결·분리 시
  Card->>Receiver: RefreshCardEffects(this)
```

- **최초 등록 시 1회 초기화**: 객체가 생성되면 기존 카드 상태를 적용한다. 카드 연결이 없는 경우 기본값이 사용된다.
- **변경 시 알림**: 카드의 획득·연결·해제 시 관련 대상의 수신자를 갱신한다. PR #2의 현재 구현은 Player와 Enemy 수신 그룹 모두를 갱신하는 단순한 1차 방식이다.
- **해제 시 정리**: `OnDisable` 등에서 등록을 해제한다. 동일 수신자의 중복 등록을 피한다.
- **계산 순서**: 카드를 획득한 리스트 순서로 루트 체인을 순회하며 같은 속성의 결과를 누적한다. `×2` 후 `+3`과 `+3` 후 `×2`는 다르므로 UI 순서도 중요하다.
- **대상 정책**: 현재 구현에서 Target 카드가 없는 기존 Physics 체인은 Player에 적용한다. World/전체 적, 특정 적의 식별, Target 카드의 실제 보상 생성은 미완성이다.
- **값의 위치**: 기본 이동 속도·점프력·중력·마찰·탄성은 `PlayerPhysicsEffects`가 관리한다. `CardEffectEvaluator`는 수정 규칙만 계산한다.

## 4. 데이터 수명과 직렬화

- `CardManager`는 씬 루트로 분리한 뒤 `DontDestroyOnLoad`로 씬 전환 중 목록을 유지하도록 구성한다.
- 보유 목록은 `[SerializeReference]`를 적용하고 연결 필드에도 관리 참조를 사용한다. 추상 `CardInstance` 파생 타입과 연결 객체의 정체성을 **동일한 직렬화 호스트 내에서** 보존하려는 목적이다.
- `[SerializeReference]` 자체는 실행 중 수정된 카드를 게임 종료 후 저장하는 기능이 아니다. 영구 세이브는 추후 카드 고유 ID, 카드별 값, 연결 카드 ID, 루트 적용 순서 등을 파일로 기록해야 한다.
- `CardCombinationManager`는 조합 규칙 데이터를 유지한 채 `CardManager`의 하위 구성 요소로 이동한다. 기존 Inspector 규칙을 삭제하지 않도록 주의한다.
- 씬 전환 시 영속 `CardManager`와 씬 범위의 `MapManager`·`UIManager` 간 참조를 다시 확인해야 한다. 씬 재로드 및 중복 매니저 생성에 대한 Play Mode 검증이 필수다.

## 5. UIManager — 화면 책임만 유지

- `InventoryUI`는 `CardManager.Inventory`를 읽어 단일 카드 또는 선형 체인을 블록으로 표시한다.
- 드래그·드롭은 `InventoryUI` → `CardManager.TryConnect` → `CardCombinationManager` 경로로 수행한다.
- 연결·해제 후 `CardManager.InventoryChanged`가 발생하면 열린 인벤토리 화면을 재생성한다. 드래그 중에는 종료 시점까지 화면 갱신을 보류한다.
- 보상 선택 화면의 열기·닫기, 시간 정지·복구는 `UIManager`에 남긴다. 카드 획득의 실제 기록은 `CardManager.AddCard`가 수행한다.
- `InventoryCardUI`, `CombinedCardUI`, `CombinedBlockUI`, `ScratchBlockGraphic`은 데이터를 복제하거나 카드 효과를 계산하지 않는다.

### 합성 카드 UI 계층 개편 (PR #3 · 코드 제출, Unity 검증 전)

PR #3은 `master`에 병합되었다. 아래는 해당 UI 계층 구조이며, Unity Play Mode의 레이아웃/참조 검증은 별도다. 논리적인 카드 연결은 `CardInstance.parentCard` / `childCard`로만 유지하며 Unity Transform의 부모·자식 관계와 무관하다.

```text
CardContainer
└── CombinedCard                   [CombinedCardUI, InventoryCardUI]
    ├── Block 01                   [CombinedBlockUI]
    │   ├── Icon
    │   ├── CardName
    │   └── Unlink Button
    │       └── Text (TMP)
    ├── Block 02                   [동일한 자식 구조]
    └── Block 03                   [동일한 자식 구조]
```

- `CombinedCardUI`가 블록을 직접 형제로 생성하고, 카드 체인의 순서를 따라 겹침 위치를 배치한다. 기존 `BlockContainer`와 루트 `VerticalLayoutGroup`, `ContentSizeFitter`는 제거 대상이다.
- `CombinedBlock.prefab`의 미사용 `Header`, `ChildSlot`, `BackGround`, 내부 `Canvas`를 제거한다. 실제 표시 요소만 유지한다.
- 합성 카드 전체 드래그는 `InventoryCardUI`, 개별 블록 해제 버튼은 `CombinedBlockUI`가 담당한다. `CardManager`의 데이터 연결 로직은 변경하지 않는다.
- **탐색 정책:** `FindObjectOfType`, `FindFirstObjectByType`, `FindAnyObjectByType`, `FindObjectsOfType` 등 전역 객체 자동 탐색은 새 코드에서 사용하지 않는다. Inspector 직렬화 참조 또는 명시적 의존성 전달을 사용한다.
- Unity 실행·레이아웃·버튼 Raycast 검증 전에는 PR #3을 완료로 간주하지 않는다.

## 6. MapManager와 GameManager — 다른 매니저와의 관계

- `GameManager`는 플레이어 등록과 최상위 매니저 참조를 제공한다. 개별 카드 연산·방 지형 로직은 포함하지 않는다.
- `MapManager`는 방 생성·진행의 주체로 남고, `RoomMaker`가 지형, `RoomEnemySpawner`가 적 생성·전멸 통지를 맡는다.
- 방 클리어 시 `MapManager`는 `CardManager.ShowCardSelection`을 호출하고, 카드가 선택되면 `CardManager`가 인스턴스를 보유 목록에 추가한다.
- 플레이어 또는 적이 등장하면 효과 수신자가 `CardManager`에 등록해 현재 카드 상태를 적용한다. 적 효과 수신자는 **확장 목표**이며 PR #2에서 직접 구현되지는 않았다.

## 7. 변경과 검증 경계

- PR #2·#3은 `master`에 병합되었다. 다만 이 문서에서 Unity 6000.4.0f1의 실제 컴파일·씬 재입장·연결/분리·Inspector 참조 검증 완료를 주장하지 않는다.
- 카드 목록이 `UIManager`에서 제거되므로 이전 씬의 직렬화 필드에 저장된 실제 카드가 있었다면 별도 데이터 이전이 필요하다. 이번 확인 시점의 `SampleScene` 인벤토리 목록은 비어 있다.
- `GameManager`에서 현재 플레이어를 조회하는 방식과 신규 수신자 초기화 순서를 함께 검증한다.
- 장기 작업: 대상 카드의 생성·적용 범위, 효과 종류 확장, 저장 파일 포맷, 효과 순서 UI, 중복 지속 매니저 정리.

## 8. 실제 Unity 씬 계층 구조 (현행)

`SampleScene.unity`에서 확인한 상위 배치다. **소스 코드의 책임 분류**와 **Hierarchy의 물리적 소속**을 구분한다.

```text
SampleScene
├── PersistentSystems
│   └── GameManager
├── Managers
│   ├── MapManager       (같은 GameObject의 MapTree/RoomMaker 등 컴포넌트 포함 가능)
│   ├── CardManager
│   ├── CardCombinationManager
│   └── UIManager
├── UIRoot
│   ├── Grid
│   │   └── GameMap
│   ├── MiniMap
│   │   ├── MapCanvas
│   │   ├── MiniMapCamera
│   │   └── RealMiniMapCanvas
│   └── CardUI
├── EnemySpawner
│   └── EnemyContainer
├── Global Light 2D
└── EventSystem
```

**주의 사항:** `EnemySpawner`는 **현재 최상위 오브젝트**다. 다음 Hierarchy 개선 단계에서 `Managers` 또는 `World` 아래로 이동할지는 실제 참조와 생명주기를 검사한 뒤 결정한다. `Player`는 `MapManager`가 런타임에 생성하므로 상위 씬 목록에 미리 나타나지 않을 수 있다.

## 9. 문서·코드 운영 규칙

- 새 기능을 설명할 때 **매니저 → 기능 → 하위 실행기·데이터 → 진입점 → 테스트** 순서로 적는다.
- 매니저 간 호출 방향을 변경할 때 반드시 본 문서의 의존 관계와 진입점을 수정한다.
- `TryConnect`, `GenerateRoom`, `ClearStage`처럼 상태를 실제로 변경하는 책임은 한곳에 둔다.
- 실제 코드와 목표 설계를 구분하고, 구현 여부는 [`REFACTOR_ROADMAP.md`](REFACTOR_ROADMAP.md) 체크리스트로 추적한다.
- Git 커밋 제목은 **`[작업 종류] 세부 내용`** 형식을 따른다. 예: `[Update Docs] 리팩터링 체크리스트와 매니저 책임 정리`.
- **문서**는 `master`에 직접 수정한다. 코드만 변경하는 경우 검토 가능한 코드/파일을 우선 제공하고, Unity **씬·프리팹 변경**이 필요한 경우에만 PR로 검토한다. 검증하지 않은 항목은 완료 처리하지 않는다.

## 10. 방 생성·다음 스테이지 경계 (2026-12-02)

[절차적 방 생성 기술 설계](ROOM_GENERATION_DESIGN.md)를 따른다. `MapTree`는 현재 스테이지 그래프를, `RoomMaker`는 방별 지형·문과 접근성 판정을, `RoomData`는 재방문 스냅샷을, `MapManager`는 보스 처치 후 다음 스테이지 생성을 소유한다. `RoomEnemySpawner`는 일반/보스 적 스폰을 분기한다. 카드·플레이어 상태는 스테이지 사이에 유지하고 히든 스테이지 자동 생성은 후속 과제다.

`RoomMaker`의 기본 프로필은 **플레이어 프리팹의 카드 효과 적용 전 값**을 참조한다. 실제 능력과 기본 능력을 혼용하지 않는다. 방 크기 면적·종횡비 분포와 필수 적 공간 선예약은 후속 개선 항목이다.

## 11. 플레이어 이동·점프 횟수의 책임

| 구성 요소 | 소유하거나 수행하는 일 |
|---|---|
| `PlayerPhysicsEffects` | 걷기·점프 임펄스·중력·최대 점프 횟수의 기본값과 현재 적용값, 카드로 인한 총 추가 점프 횟수 반영 진입점 |
| `Playercontroller` | 이동/달리기 입력, `Rigidbody2D`의 실제 속도·점프 임펄스, 사용한 점프 횟수·착지 초기화 |
| `RoomMaker` | 카드 적용 전 기본 달리기·2단 점프와 충돌체를 이용한 플랫폼 간 접근성 근사 검증 |
| `CardManager` 및 효과 평가 | 카드 체인 결과 계산과 수신자 갱신. **점프 횟수 증가 특수 카드 연동은 아직 미완성** |

- 기본 점프 횟수는 **2**다. 점프 횟수 증가 카드는 기본 더블 점프 해금이 아니라 **추가 횟수 보너스**다.
- 별도의 카드 적용 값이 존재해도 필수 경로를 생성하는 `RoomMaker`에는 기본 능력을 제공한다.
- `PlayerPhysicsEffects.SetBonusJumpCount(int)`는 누적 덧셈이 아니라 **현재 카드로 인한 총 보너스**를 전달받는 계약이다.
- 플레이어 이동 수치·궤적 시뮬레이션·테스트 조건은 [PLAYER_MOVEMENT_SPEC.md](PLAYER_MOVEMENT_SPEC.md)에서 자세히 관리한다.

## 12. 문서 책임 경계

- [GAME_DESIGN.md](GAME_DESIGN.md): **콘텐츠와 플레이 경험만** 다룬다. 클래스, 함수, 직렬화, Inspector 조정과 검증 체크리스트는 넣지 않는다.
- [ROOM_GENERATION_DESIGN.md](ROOM_GENERATION_DESIGN.md): 방 크기 모델, 플랫폼 배치, 노이즈, 이동 경로, 영속성·생성 실패 정책.
- [PLAYER_MOVEMENT_SPEC.md](PLAYER_MOVEMENT_SPEC.md): 기본/카드 적용 능력, 달리기·점프 횟수·물리 계산 계약.
- 이 문서: 데이터 소유권, 호출·의존 관계, 코드 구조.
- [REFACTOR_ROADMAP.md](REFACTOR_ROADMAP.md): 구현 현황과 Unity 검증 여부·회귀 테스트.

**설계 확정 ≠ 코드 반영 ≠ Play Mode 검증**을 문서 전반에 일관되게 적용한다.

## 13. 문 이동의 입력·상태 소유권 (2026-12-02 코드 교체본)

> **코드 교체본 제공, GitHub master 소스 미적용, Unity 검증 대기.**

| 구성 요소 | 이동 책임 |
|---|---|
| `Door` | 원본 노드, 목적지 노드, 열림·근접 상태, 목적지 안내. 접촉 이벤트는 이동을 시작하지 않음 |
| `Playercontroller` | Space 입력 시 열린 문 상호작용 우선, 그 외에는 점프. 전환 시 이동·달리기·점프 상태 초기화 |
| `MapManager` | `TryTravelThroughDoor`에서 문의 소속·개방·실제 연결·클리어·중복/쿨다운을 확인하고 방 전환 소유 |
| `RoomMaker` | 문 생성 시 출발·목적 노드 주입, 목적 방에서 이전 방으로 돌아가는 문 플랫폼 위치 검색 |
| `RoomData` | 기존 `Platform.targetNode`로 복귀 위치 재구성; 문마다 새로운 스폰 데이터 필드를 요구하지 않음 |
| `MiniMap` | 기존 `LateUpdate`로 현재 노드에 맞춰 위치 갱신 |

문은 `MapManager.currentNode`를 직접 바꾸지 않는다. 보스 클리어 후 다음 스테이지 전환은 문 이동과 분리된 기존 흐름을 유지한다. 임시 안내는 `Door.OnGUI`로 구현하므로 새로운 씬·프리팹 참조가 필요 없다. 상세 흐름은 [방 생성 기술 문서](ROOM_GENERATION_DESIGN.md)를, 적용/테스트 여부는 [R-07](REFACTOR_ROADMAP.md)을 따른다.

## 15. 시작 검 공격과 적 피해 처리 (2026-12-03 Draft PR)

- **`SwordAttack`:** 플레이어 프리팹에 별도 컴포넌트로 연결한다. `PlayerInput`의 `Player/Attack`(마우스 왼쪽 버튼)을 구독하며 `Playercontroller`의 달리기·점프·문 상호작용과 공격을 분리한다. 마지막 수평 이동 입력으로 공격 방향을 정한다.
- **공격 판정:** 플레이어 앞쪽 사각형 범위에 포함된 `EnemyLife`만 피해를 받는다. 한 번 공격에 동일 적의 복수 콜라이더가 중복 피해를 받지 않도록 한다. `Ground` 태그의 지형을 관통하는 공격은 차단한다. 초기 쿨다운 0.35초, 사거리 1.5 월드 단위, 기본 공격력 10이다.
- **공격 연출:** 외부 이미지/애니메이션 없이 런타임 `LineRenderer`로 짧은 베기 궤적을 표시한다. 정식 검 스프라이트/애니메이션·효과음은 후속 콘텐츠다.
- **`EnemyLife`:** 적 체력의 단일 소유자(초기 체력 30)이며, 체력이 0이면 `Die()`에서 기존 `RoomEnemySpawner.NotifyEnemyDied`를 정확히 한 번 호출한다. 다른 적 생성·방 클리어·카드 보상 로직은 기존 흐름을 사용한다. 플레이어의 `IDamagable`과 적 `EnemyLife`를 혼합하지 않는다.
- **`CardEffectEvaluator.EvaluateStat` / `CardManager.GetModifiedStatValue`:** 기존 물리 카드와 동일한 카드 루트·숫자 연산 순서로 `StatType.AttackPower`를 평가한다. `SwordAttack`은 공격 순간 해당 결과를 조회한다. 카드 효과의 UI와 타입 관계는 바꾸지 않는다.
- **현재 범위:** 검 시작 공격만 구현. 활·창·철퇴, 무기 획득·교체, 적 방어력 적용, 보스 전용 전투 연출은 보상 시스템 후속 작업으로 보류한다.
- **상태:** 작업 브랜치의 Draft PR 코드 제안, **Unity 컴파일/Play Mode 검증 전**. 검증 없이 병합하지 않는다.


## 후속 설계: 적 유형별 프리팹과 행동 컴포넌트 분리 (미구현)

- 현재 Enemy.prefab + EnemyController.ConfigureArchetype의 유형별 분기 구조를 독립적인 적 프리팹 및 행동 컴포넌트로 교체하는 방향이다.
- Chaser, Skirmisher, Armored, Guardian, Charger, Boss는 각각 전용 프리팹과 행동 컴포넌트를 갖는다. 원거리형은 추가 후보이며 이름과 세부 행동은 미정이다.
- 체력은 기존 EnemyLife, 이동 및 넉백·착지·경직 처리는 공통 EnemyMotor/EnemyHitReaction(이름 가안), 공격 예고/판정/취소는 재사용 가능한 EnemyAttack(이름 가안)에 분리한다. 적별 행동 컴포넌트만 추적·대기·공격 선택 및 고유 행동을 결정한다.
- 프리팹 Inspector에서 색상, 체력, 이동 속도, 공격 프로필 및 넉백 저항을 설정한다. 스폰 시 유형별 switch로 값을 덮어쓰지 않는다.
- 공통 EnemyActor(이름 가안) 또는 공통 인터페이스로 스폰 초기화, 생존 추적 및 피격 참조를 통일한다. RoomEnemySpawner와 EnemyLife, SwordAttack의 기존 EnemyController 직접 의존성을 함께 이전하며, 사망 통지와 방 클리어는 정확히 한 번 유지한다.
- RoomEnemySpawner는 유형별 프리팹을 직접 참조하고 행동의 세부 내용을 알지 않는다. 프리팹/씬 참조와 스크립트 GUID를 이전한 뒤에만 기존 EnemyController를 제거한다.
- 현재 적끼리의 충돌 무시 정책은 유지 여부를 별도 결정한다. 집단 배치의 간격 유지/겹침 방지는 별도 검증한다.
- Unity 프리팹·씬 변경은 기존 작업 원칙대로 PR에서 검토한다. 컴파일, Missing Script/Reference, 모든 유형 스폰, 공격 예고와 취소, 넉백/착지, 방 클리어 및 보스 전환 검증 전에는 완료 처리하지 않는다.

## V13.8 그래프 설계 마감 및 V13.9 인계 (2026-12-17)
최신 논리 그래프/게임성 계획 계약, 실제 Unity 진단 CSV 재집계, 이전 버전의 설계 변경 이유, 영역 설계 재개 절차는 [V13_GRAPH_DESIGN_RECORD.md](V13_GRAPH_DESIGN_RECORD.md)를 기준으로 한다. 기존 방 생성 및 물리 미리보기/런타임의 동작은 아직 V13.8로 교체되지 않았다. 아래 이력의 '미검증' 문구는 작성 당시 상태이며, 최신 논리 진단 결과는 마감 문서에서 확인한다.

- 공간 구조 체계와 게임성 구성 체계는 논리 그래프에서 연결되되 별도 책임이다. RoomV12GraphGenerator.GenerateRoutes -> RoomV13CompositionPlanner.ChooseLayout -> RoomV13GameplayPlanner.PlanRoutes -> RoomV13BudgetAllocator.Distribute.
- Area가 예산의 단일 소유자다. Route는 순서/소속/구조 관계를 표현하고 별도 예산 소유자가 아니다. GrowthRootId와 EntryId는 분리될 수 있다.
- 신규 모듈은 순수 C# 및 Editor 진단 범위다. MapManager, RoomMaker 기존 물리 생성, RoomEnemySpawner 및 씬/프리팹 통합은 다음 단계 이후의 별도 작업이다.
