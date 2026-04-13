using OctoberStudio.Easing;
using OctoberStudio.Extensions;
using OctoberStudio.UI;
using OctoberStudio.Upgrades;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.TextCore.Text;
using UnityEngine.InputSystem;

namespace OctoberStudio
{
    public class PlayerBehavior : MonoBehaviour
    {
        //用于播放音效时的哈希标识符（避免用字符串）
        private static readonly int DEATH_HASH = "Death".GetHashCode();
        private static readonly int REVIVE_HASH = "Revive".GetHashCode();
        private static readonly int RECEIVING_DAMAGE_HASH = "Receiving Damage".GetHashCode();

        //单例模式，方便全局访问当前玩家对象
        private static PlayerBehavior instance;
        public static PlayerBehavior Player => instance;

        //角色数据数据库，提供选中角色Prefab等数据源
        [SerializeField] CharactersDatabase charactersDatabase;

        [Header("Stats")]
        [SerializeField, Min(0.01f)] float speed = 2; // 基础移动速度
        [SerializeField, Min(0.1f)] float defaultMagnetRadius = 0.75f; // 吸经验半径
        [SerializeField, Min(1f)] float xpMultiplier = 1;// 经验倍率
        [SerializeField, Range(0.1f, 1f)] float cooldownMultiplier = 1; // 冷却时间倍率
        [SerializeField, Range(0, 100)] int initialDamageReductionPercent = 0; // 初始减伤百分比
        [SerializeField, Min(1f)] float initialProjectileSpeedMultiplier = 1; // 投射速度倍率
        [SerializeField, Min(1f)] float initialSizeMultiplier = 1f;// 子弹大小倍率
        [SerializeField, Min(1f)] float initialDurationMultiplier = 1f;// 持续时间倍率
        [SerializeField, Min(1f)] float initialGoldMultiplier = 1;// 金币倍率

        [Header("References")]//组件引用
        [SerializeField] HealthbarBehavior healthbar;// 血条组件
        [SerializeField] Transform centerPoint; // 玩家中心点
        [SerializeField] PlayerEnemyCollisionHelper collisionHelper;// 碰撞辅助

        public static Transform CenterTransform => instance.centerPoint;
        public static Vector2 CenterPosition => instance.centerPoint.position;

        [Header("Death and Revive")]
        [SerializeField] ParticleSystem reviveParticle;

        [Space]
        [SerializeField] SpriteRenderer reviveBackgroundSpriteRenderer;
        [SerializeField, Range(0, 1)] float reviveBackgroundAlpha;
        [SerializeField, Range(0, 1)] float reviveBackgroundSpawnDelay;
        [SerializeField, Range(0, 1)] float reviveBackgroundHideDelay;

        [Space]
        [SerializeField] SpriteRenderer reviveBottomSpriteRenderer;
        [SerializeField, Range(0, 1)] float reviveBottomAlpha;
        [SerializeField, Range(0, 1)] float reviveBottomSpawnDelay;
        [SerializeField, Range(0, 1)] float reviveBottomHideDelay;

        [Header("Other")]
        [SerializeField] Vector2 fenceOffset;
        [SerializeField] Color hitColor;
        [SerializeField] float enemyInsideDamageInterval = 2f;

        public event UnityAction onPlayerDied;

        public float Damage { get; private set; } // 当前攻击力
        public float MagnetRadiusSqr { get; private set; } // 磁力半径平方
        public float Speed { get; private set; } // 当前移动速度

        public float XPMultiplier { get; private set; }
        public float CooldownMultiplier { get; private set; }
        public float DamageReductionMultiplier { get; private set; }
        public float ProjectileSpeedMultiplier { get; private set; }
        public float SizeMultiplier { get; private set; }
        public float DurationMultiplier { get; private set; }
        public float GoldMultiplier { get; private set; }

        public Vector2 LookDirection { get; private set; }// 当前朝向
        public bool IsMovingAlowed { get; set; } // 是否允许移动

        private bool invincible = false;

        private List<EnemyBehavior> enemiesInside = new List<EnemyBehavior>();

        private CharactersSave charactersSave;
        public CharacterData Data { get; set; }
        private CharacterBehavior Character { get; set; }



        [Header("手动修改")]
        public Animator anim;//接入Spine动画机
        private float inputX, inputY;
        private float StopX, StopY;
        private bool isRunning = false;


        private void Awake()
        {
            charactersSave = GameController.SaveManager.GetSave<CharactersSave>("Characters");
            Data = charactersDatabase.GetCharacterData(charactersSave.SelectedCharacterId);

            Character = Instantiate(Data.Prefab).GetComponent<CharacterBehavior>();
            Character.transform.SetParent(transform);
            Character.transform.ResetLocal();

            instance = this;
            healthbar.Init(Data.BaseHP);
            healthbar.SetAutoHideWhenMax(true);
            healthbar.SetAutoShowOnChanged(true);

            RecalculateMagnetRadius(1);
            RecalculateMoveSpeed(1);
            RecalculateDamage(1);
            RecalculateMaxHP(1);
            RecalculateXPMuliplier(1);
            RecalculateCooldownMuliplier(1);
            RecalculateDamageReduction(0);
            RecalculateProjectileSpeedMultiplier(1f);
            RecalculateSizeMultiplier(1f);
            RecalculateDurationMultiplier(1);
            RecalculateGoldMultiplier(1);

            LookDirection = Vector2.right;

            IsMovingAlowed = true;




        }



        private void Update()
        {
            if (healthbar.IsZero) return;

            foreach (var enemy in enemiesInside)
            {
                if (Time.time - enemy.LastTimeDamagedPlayer > enemyInsideDamageInterval)
                {
                    TakeDamage(enemy.GetDamage());
                    enemy.LastTimeDamagedPlayer = Time.time;
                }
            }

            if (!IsMovingAlowed) return;

            var input = GameController.InputManager.MovementValue;


            // 记录原始输入值（四向判断用）
            inputX = input.x;
            inputY = input.y;



            if (inputX > 0.5f) { inputX = 1; inputY = 0; }
            else if (inputX < -0.5f) { inputX = -1; inputY = 0; }
            else if (inputY > 0.5f && inputX > -0.5f && inputX < 0.5f) { inputX = 0; inputY = 1; }
            else if (inputY < -0.5f && inputX > -0.5f && inputX < 0.5f) { inputX = 0; inputY = -1; }
            else { inputX = 0; inputY = 0; } // 静止时也归零

            // 保存上一次方向（用于静止状态播放对应Idle动画）
            if (inputX != 0 || inputY != 0)
            {
                StopX = inputX;
                StopY = inputY;


            }

            // 传给 Spine 动画机
            anim.SetFloat("InputX", StopX);
            anim.SetFloat("InputY", StopY);




            // 💥 判断移动强度 → 设定跑 / 走 / 停止状态
            float magnitude = input.magnitude;

            // 默认是走路
            int moveSpeed = 1;


            var gamepad = Gamepad.current;
            var keyboard = Keyboard.current;

            isRunning = false;

            if (gamepad != null && gamepad.leftShoulder.isPressed)
                isRunning = true;

            if (keyboard != null && keyboard.spaceKey.isPressed)
                isRunning = true;

            //InputManager当中绑定了键盘空格和手柄肩键
            if (isRunning)
            {
                moveSpeed = 2;
            }




            // 其他平台（如安卓）根据输入强度判断是否为跑（这一段在PC端会被注释掉）
            //if (magnitude > 0.8)
            //{
            //    moveSpeed = 2;
            //}




            // 如果没输入，设置为静止
            if (magnitude < 0.1f)
            {
                moveSpeed = 0;
            }

            if (CanMove)
            {
                anim.SetInteger("Speed", moveSpeed);
            }






            if (!CanMove) return;

            //原版逻辑
            float joysticPower = input.magnitude;
            Character.SetSpeed(joysticPower);

            if (!Mathf.Approximately(joysticPower, 0) && Time.timeScale > 0)
            {
                var frameMovement = input * Time.deltaTime * Speed;

                if (StageController.FieldManager.ValidatePosition(transform.position + Vector3.right * frameMovement.x, fenceOffset))
                {
                    transform.position += Vector3.right * frameMovement.x;
                }

                if (StageController.FieldManager.ValidatePosition(transform.position + Vector3.up * frameMovement.y, fenceOffset))
                {
                    transform.position += Vector3.up * frameMovement.y;
                }


                collisionHelper.transform.localPosition = Vector3.zero;



                Character.SetLocalScale(new Vector3(input.x > 0 ? 1 : -1, 1, 1));

                LookDirection = input.normalized;
            }
        }

        public bool CanMove = true;

        public void PlayAttackAnimation()
        {
            float magnitude = GameController.InputManager.MovementValue.magnitude;

            //if (magnitude > 0.1f)
            //{
            //    anim.SetInteger("Speed", 3); // 移动攻击
            //    Debug.Log("移动攻击");
            //}
            //else
            //{
            //    anim.SetInteger("Speed", 4); // 静止攻击
            //    Debug.Log("静止攻击");
            //}
            anim.SetInteger("Speed", 3); // 移动攻击

        }



        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        /// 判断某个目标是否在磁力吸附范围内
        public bool IsInsideMagnetRadius(Transform target)
        {
            return (transform.position - target.position).sqrMagnitude <= MagnetRadiusSqr;
        }
        /// 重新计算经验吸附范围半径（平方值）
        public void RecalculateMagnetRadius(float magnetRadiusMultiplier)
        {
            MagnetRadiusSqr = Mathf.Pow(defaultMagnetRadius * magnetRadiusMultiplier, 2);
        }
        /// 重新计算角色移动速度
        public void RecalculateMoveSpeed(float moveSpeedMultiplier)
        {
            Speed = speed * moveSpeedMultiplier;
        }
        /// 重新计算攻击力（可加上升级加成）
        public void RecalculateDamage(float damageMultiplier)
        {
            Damage = Data.BaseDamage * damageMultiplier;
            if (GameController.UpgradesManager.IsUpgradeAquired(UpgradeType.Damage))
            {
                Damage *= GameController.UpgradesManager.GetUpgadeValue(UpgradeType.Damage);
            }
        }
        /// 重新计算最大生命值（基础生命 + 升级加成）
        public void RecalculateMaxHP(float maxHPMultiplier)
        {
            var upgradeValue = GameController.UpgradesManager.GetUpgadeValue(UpgradeType.Health);
            healthbar.ChangeMaxHP((Data.BaseHP + upgradeValue) * maxHPMultiplier);
        }
        /// 重新计算经验倍率
        public void RecalculateXPMuliplier(float xpMultiplier)
        {
            XPMultiplier = this.xpMultiplier * xpMultiplier;
        }
        /// 重新计算技能冷却缩放倍率
        public void RecalculateCooldownMuliplier(float cooldownMultiplier)
        {
            CooldownMultiplier = this.cooldownMultiplier * cooldownMultiplier;
        }
        /// 重新计算伤害减免倍率（例如护甲系统）
        public void RecalculateDamageReduction(float damageReductionPercent)
        {
            DamageReductionMultiplier = (100f - initialDamageReductionPercent - damageReductionPercent) / 100f;

            if (GameController.UpgradesManager.IsUpgradeAquired(UpgradeType.Armor))
            {
                DamageReductionMultiplier *= GameController.UpgradesManager.GetUpgadeValue(UpgradeType.Armor);
            }
        }
        /// 重新计算投射物速度倍率
        public void RecalculateProjectileSpeedMultiplier(float projectileSpeedMultiplier)
        {
            ProjectileSpeedMultiplier = initialProjectileSpeedMultiplier * projectileSpeedMultiplier;
        }
        /// 重新计算角色尺寸倍率（可能影响技能范围）
        public void RecalculateSizeMultiplier(float sizeMultiplier)
        {
            SizeMultiplier = initialSizeMultiplier * sizeMultiplier;
        }
        /// 重新计算技能持续时间倍率
        public void RecalculateDurationMultiplier(float durationMultiplier)
        {
            DurationMultiplier = initialDurationMultiplier * durationMultiplier;
        }
        /// 重新计算金币倍率
        public void RecalculateGoldMultiplier(float goldMultiplier)
        {
            GoldMultiplier = initialGoldMultiplier * goldMultiplier;
        }
        /// 按百分比恢复血量（常用于吸血、等级提升）
        public void RestoreHP(float hpPercent)
        {
            healthbar.AddPercentage(hpPercent);
        }
        /// 恢复固定 HP（会叠加治疗加成）
        public void Heal(float hp)
        {
            healthbar.AddHP(hp + GameController.UpgradesManager.GetUpgadeValue(UpgradeType.Healing));
        }
        /// 复活流程：播放动画、无敌、恢复满血
        public void Revive()
        {
            Character.PlayReviveAnimation();
            reviveParticle.Play();

            invincible = true;
            IsMovingAlowed = false;
            healthbar.ResetHP(1f);

            Character.SetSortingOrder(102);

            reviveBackgroundSpriteRenderer.DoAlpha(0f, 0.3f, reviveBottomHideDelay).SetUnscaledTime(true).SetOnFinish(() => reviveBackgroundSpriteRenderer.gameObject.SetActive(false));
            reviveBottomSpriteRenderer.DoAlpha(0f, 0.3f, reviveBottomHideDelay).SetUnscaledTime(true).SetOnFinish(() => reviveBottomSpriteRenderer.gameObject.SetActive(false));

            GameController.AudioManager.PlaySound(REVIVE_HASH);
            EasingManager.DoAfter(1f, () =>
            {
                IsMovingAlowed = true;
                Character.SetSortingOrder(0);
            });

            EasingManager.DoAfter(3, () => invincible = false);
        }
        /// 敌人或敌方投射物进入触发范围（如贴身伤害）
        public void CheckTriggerEnter2D(Collider2D collision)
        {
            if (collision.gameObject.layer == 7)// 敌人
            {
                if (invincible) return;

                var enemy = collision.GetComponent<EnemyBehavior>();

                if (enemy != null)
                {
                    enemiesInside.Add(enemy);
                    enemy.LastTimeDamagedPlayer = Time.time;

                    enemy.onEnemyDied += OnEnemyDied;
                    TakeDamage(enemy.GetDamage());
                }
            }
            else
            {
                if (invincible) return;

                var projectile = collision.GetComponent<SimpleEnemyProjectileBehavior>();
                if (projectile != null)
                {
                    TakeDamage(projectile.Damage);
                }
            }
        }
        /// 敌人退出碰撞范围，解除贴身持续伤害
        public void CheckTriggerExit2D(Collider2D collision)
        {
            if (collision.gameObject.layer == 7)
            {
                if (invincible) return;

                var enemy = collision.GetComponent<EnemyBehavior>();

                if (enemy != null)
                {
                    enemiesInside.Remove(enemy);
                    enemy.onEnemyDied -= OnEnemyDied;
                }
            }
        }
        /// 敌人死亡时取消贴身触发
        private void OnEnemyDied(EnemyBehavior enemy)
        {
            enemy.onEnemyDied -= OnEnemyDied;
            enemiesInside.Remove(enemy);
        }

        private float lastTimeVibrated = 0f;

        /// 玩家受伤时触发（敌人攻击或子弹命中）
        public void TakeDamage(float damage)
        {
            if (invincible || healthbar.IsZero) return;

            healthbar.Subtract(damage * DamageReductionMultiplier);// 实际减伤

            Character.FlashHit();// 播放受击特效

            if (healthbar.IsZero) // 死亡
            {
                Character.PlayDefeatAnimation();
                Character.SetSortingOrder(102);

                reviveBackgroundSpriteRenderer.gameObject.SetActive(true);
                reviveBackgroundSpriteRenderer.DoAlpha(reviveBackgroundAlpha, 0.3f, reviveBackgroundSpawnDelay).SetUnscaledTime(true);
                reviveBackgroundSpriteRenderer.transform.position = transform.position.SetZ(reviveBackgroundSpriteRenderer.transform.position.z);

                reviveBottomSpriteRenderer.gameObject.SetActive(true);
                reviveBottomSpriteRenderer.DoAlpha(reviveBottomAlpha, 0.3f, reviveBottomSpawnDelay).SetUnscaledTime(true);

                GameController.AudioManager.PlaySound(DEATH_HASH);

                EasingManager.DoAfter(0.5f, () =>
                {
                    onPlayerDied?.Invoke(); // 通知死亡
                }).SetUnscaledTime(true);

                GameController.VibrationManager.StrongVibration();
            }
            else
            {
                // 非致死的受击表现
                if (Time.time - lastTimeVibrated > 0.05f)
                {
                    GameController.VibrationManager.LightVibration();
                    lastTimeVibrated = Time.time;
                }

                GameController.AudioManager.PlaySound(RECEIVING_DAMAGE_HASH);
            }
        }
    }
}