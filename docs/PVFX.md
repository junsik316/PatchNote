# PatchNote 전투·환경 이펙트

[Studio Deimos / nerijs — PVFX Foundry 1.4.0](https://nerijs.itch.io/pvfx-foundry) · CC0 1.0. 제작자는 엔진과 효과 코드 개발에 AI 보조를 사용했다고 공개했다.

원본 ZIP의 effects/{source}/{tier}/grid/sprite-sheet.png 중 26개를 그대로 가져왔다. Clips.json은 manifest.json의 좌상단 좌표, 피벗, 프레임 시간을 게임용으로 정리한 파일이다. Wave는 비행 중 사라지지 않도록 2,3,4,3번 프레임을 반복하고 중심을 조정했다.

## 효과 변경

Assets/Resources/PatchNoteArt/VFX/Clips.json 상단 bindings에서 effect는 유지하고 clip을 다른 key로 변경한다. 예를 들어 EnemySlash의 clip만 Thrust로 바꾸면 플레이어의 검격은 그대로다. 재생을 끄려면 해당 clip을 빈 문자열로 둔다. 플레이 모드를 다시 시작해 확인한다.
width는 월드 단위 너비, px/py는 원본 프레임 좌상단 기준 피벗이다. 새 시트는 같은 폴더에 넣고 Point, No mipmaps, NPOT None, Compression None으로 임포트한 뒤 clips에 원본 프레임 위치와 ms를 등록한다. 같은 이름의 기존 시트만 교체할 때도 프레임 규격을 확인한다.
기존 .gitattributes의 PatchNoteArt 하위 PNG 예외를 유지한다. 전체 ZIP을 Assets에 복사하거나 프로젝트 전체에 git add --renormalize를 적용할 필요가 없다.

## 시트 목록

- Slash — melee/quickdraw-slash (strict)
- Wave — wind/wind-slash-wave (strict)
- Parry — impacts/perfect-parry-flash (lit)
- Break — impacts/guard-crush-shatter (lit)
- Hit — impacts/hit-spark (strict)
- Death — impacts/death-poof (strict)
- Jump — movement/footstep-puff (strict)
- Double — movement/double-jump-ring (strict)
- Land — smoke/landing-dust (strict)
- Slam — impacts/ground-slam (strict)
- Charge — melee/weapon-charge-glint (lit)
- Arrow — projectiles/arrow-impact (strict)
- Alert — emotes/alert-exclaim (strict)
- Sleep — status/sleep (strict)
- Stun — status/stun-stars (strict)
- Retreat — emotes/sweat-drop (strict)
- Idle — emotes/thinking-dots (strict)
- Summon — arcane/portal-summon (lit)
- Heal — holy/holy-heal (lit)
- Shield — holy/shield-bubble (lit)
- Command — status/power-up-aura (lit)
- Guard — status/fortify-armor (strict)
- Camp — crafting/campfire-sparks (lit)
- Chest — ambient/dust-motes (lit)
- Dash — movement/air-dash-burst (strict)
- Thrust — melee/spear-thrust (strict)

## 플레이 확인

- 검의 상하좌우 베기, 관통 검기, 창 풀차지, 망치 착지, 활 명중, 이단 점프와 착지 표시를 확인한다.
- 적이 쉬다가 감지하는 순간, 패링 성공, 강직도 파괴, 정예의 특수기, 캠프와 상자를 확인한다. V141Battle의 Show Formation Debug Text로 기존 진형 텍스트를 켤 수 있다.
- 방을 이동해 검기와 반복 효과가 제거되는지 확인한다. 공격 판정은 기존 전투 코드가 담당한다.
