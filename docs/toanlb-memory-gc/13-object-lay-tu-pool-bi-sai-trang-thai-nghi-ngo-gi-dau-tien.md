---
title: "Object lấy từ Pool bị sai trạng thái: Nên nghi ngờ điều gì đầu tiên?"
url: https://toanlb.dev/posts/object-lay-tu-pool-bi-sai-trang-thai-nghi-ngo-gi-dau-tien/
date: 2026-10-31
reading_time: "~14 phút đọc"
tags: [memory-garbage-collection]
---

# Object lấy từ Pool bị sai trạng thái: Nên nghi ngờ điều gì đầu tiên?

> Nguồn: https://toanlb.dev/posts/object-lay-tu-pool-bi-sai-trang-thai-nghi-ngo-gi-dau-tien/  
> Ngày đăng: 31 Oct, 2026 • ~14 phút đọc

Có một dạng bug kỳ quái mà hầu như bất kỳ anh em nào từng tự tay thiết lập hệ thống [Object Pool](https://toanlb.dev/posts/instantiate-va-destroy-thuc-su-ton-o-dau-native-cpu-hay-gc/) trong Unity cũng đều ít nhất một lần chạm trán.

Đó là lúc game đang chạy rất mượt, quái vật đợt một xuất hiện và bị tiêu diệt sạch sẽ. Nhưng bước sang đợt hai, con quái vừa được lấy từ Pool ra chưa kịp bước đi đã lăn đùng ra chết; viên đạn vừa bay ra khỏi nòng súng đã tự kích hoạt hiệu ứng va chạm nổ tung; hoặc thanh máu hiển thị một con số âm kỳ dị từ màn chơi trước. Nghiêm trọng hơn, có những con quái vật sau khi hồi sinh từ Pool thì nhận sát thương gấp đôi, gấp ba lần bình thường dù chỉ trúng đúng một phát bắn.

Những lỗi này thường được gọi chung trong giới kỹ thuật là **Stale State (Trạng thái tồn dư)**.

Bản chất của Object Pool là triệt tiêu chi phí cấp phát C++ Native bằng cách tái sử dụng instance cũ thay vì tiêu hủy. Nhưng chính việc “không bao giờ chết” này lại phá vỡ hoàn toàn những giả định cơ bản về vòng đời đối tượng mà chúng ta vốn quen thuộc khi làm việc với `Instantiate` và `Destroy`.

Khi một đối tượng lấy từ Pool ra mang trạng thái sai lệch, chúng ta nên nghi ngờ điều gì đầu tiên? Đâu là thứ tự điều tra chuẩn xác nhất để bóc tách gốc rễ vấn đề thay vì sửa chữa chắp vá?

---

## 1. Thủ phạm số một: Nhầm lẫn vòng đời giữa Awake, Start và OnEnable

Nếu phải chọn một nơi duy nhất để mở ra soi đầu tiên khi gặp lỗi trạng thái, mình luôn nhìn thẳng vào hàm `Awake()` và `Start()`.

Trong tư duy làm game thông thường với `Instantiate` và `Destroy`, vòng đời của script C# trùng khít với vòng đời tồn tại của đối tượng trong Scene:

```mermaid
flowchart LR
    subgraph INSTANTIATE_FLOW["1. Cơ Chế Instantiate & Destroy"]
        direction TB
        I1["Instantiate() Tạo Instance mới"]
        I2["Awake & Start chạy 1 lần"]
        I3["Chết -> Destroy giải phóng hoàn toàn"]
        I1 --> I2 --> I3
    end

    subgraph POOL_FLOW["2. Cơ Chế Object Pool"]
        direction TB
        P1["Awake & Start CHỈ CHẠY 1 LẦN DUY NHẤT"]
        P2["SetActive(true) -> Chỉ chạy OnEnable"]
        P3["Tái sử dụng: Awake hoàn toàn im lặng"]
        P1 --> P2 --> P3
    end

    INSTANTIATE_FLOW -->|"Chuyển sang dùng Pool"| POOL_FLOW
```

Khi dùng `Destroy`, instance C# bị tiêu hủy hoàn toàn. Lần tiếp theo gọi `Instantiate`, một instance hoàn toàn mới được sinh ra, và `Awake()` cùng `Start()` lại được thực thi từ đầu.

Nhưng khi đưa đối tượng vào Object Pool:

- Instance C# và đối tượng Native C++ **không bao giờ bị tiêu hủy** trong suốt màn chơi.
- `Awake()` và `Start()` **chỉ được gọi duy nhất một lần** trong toàn bộ vòng đời của game (ở lần đầu tiên đối tượng được sinh ra hoặc pre-warm).
- Từ lần lấy ra thứ hai trở đi, dù chúng ta có gọi `gameObject.SetActive(true)` bao nhiêu lần, `Awake()` và `Start()` vẫn hoàn toàn im lặng! Duy nhất chỉ có `OnEnable()` được kích hoạt.

Hậu quả tất yếu: Nếu trong script, chúng ta tiện tay viết các dòng thiết lập trạng thái như:

```csharp
public class StaleAwakeDemo : MonoBehaviour
{
    private int _currentHealth;
    private int _maxHealth = 100;
    private bool _isDead;
    private float _attackCooldownTimer;

    private void Awake()
    {
        // BẪY CHẾT NGƯỜI KHI DÙNG POOL:
        // Dòng này chỉ chạy 1 lần duy nhất lúc tạo pool!
        _currentHealth = _maxHealth;
        _isDead = false;
        _attackCooldownTimer = 0f;
    }
}
```

Thì con quái vật sau khi chết ở đợt một (khi `_currentHealth = 0` và `_isDead = true`) sẽ được đưa về Pool nguyên vẹn với các giá trị đó. Lần sau lấy ra, vì `Awake()` không chạy lại, con quái hồi sinh nhưng vẫn mang cờ `_isDead = true`, dẫn tới hiện tượng quái vừa hiện lên đã lập tức kích hoạt logic chết.

### Nguyên tắc phân định rạch ròi:

- **`Awake()`:** Chỉ dùng để lưu trữ tham chiếu bất biến (Cache References). Tìm kiếm component qua `GetComponent<T>()`, ánh xạ các Transform con, hoặc khởi tạo danh sách nội bộ. Những thứ này không bao giờ thay đổi giữa các lần tái sử dụng.
- **`OnEnable()` hoặc phương thức `ResetState()` tường minh:** Nơi duy nhất được phép khởi tạo trạng thái gameplay biến thiên (máu, năng lượng, trạng thái bất tử, cờ logic, bộ đếm thời gian).

Một biến thể tai hại hơn là nhét logic reset vào `Start()`. `Start()` cũng chỉ chạy một lần duy nhất trước khung hình `Update` đầu tiên. Nhiều anh em thấy đưa vào `Start()` thì lần đầu chạy đúng nên chủ quan, nhưng từ lần thứ hai lấy từ Pool ra, `Start()` cũng không bao giờ được gọi lại.

---

## 2. Thủ phạm số hai: Nhóm trạng thái ngầm ở tầng Native Engine

Nhiều trường hợp anh em đã rà soát toàn bộ các biến trong code C# và đảm bảo gán lại đầy đủ trong `OnEnable()`, nhưng đối tượng lấy ra vẫn bị lỗi: viên đạn bay giật lùi, con quái đứng đơ ở tư thế ngã gục, hoặc một tia sáng kéo dài vắt ngang bản đồ.

Nhóm lỗi này xuất phát từ việc: **Bộ nhớ C++ Native của các component tích hợp sẵn trong Unity không tự động reset khi tắt bật `SetActive()`**.

```mermaid
flowchart LR
    subgraph CSHARP_LAYER["Tầng C# Managed"]
        direction TB
        C1["Code C# đã gán hp = maxHp"]
        C2["Code C# đã gán isDead = false"]
        C1 --- C2
    end

    subgraph NATIVE_LAYER["Tầng C++ Native Bị Bỏ Quên"]
        direction TB
        N1["PhysX: Rigidbody.linearVelocity cũ"]
        N2["Graphics: TrailRenderer giữ tọa độ cũ"]
        N3["Mecanim: Animator giữ State Machine chết"]
        N1 --- N2 --- N3
    end

    CSHARP_LAYER -.->|"Không thể tự động reset"| NATIVE_LAYER
```

### A. Rigidbody & Hệ thống Vật lý (PhysX)

Khi chúng ta gọi `gameObject.SetActive(false)`, PhysX tạm thời gỡ bỏ Rigidbody khỏi cấu trúc mô phỏng broadphase, **nhưng vận tốc tuyến tính (`linearVelocity`) và vận tốc góc (`angularVelocity`) của đối tượng không hề bị xóa về 0**.

Khi lấy viên đạn ra khỏi Pool và bật `SetActive(true)` ở vị trí nòng súng mới, nếu chúng ta không can thiệp, viên đạn sẽ lập tức kế thừa toàn bộ quán tính và hướng bay từ lần bắn trước.

### B. TrailRenderer & ParticleSystem

- **TrailRenderer:** Thành phần này lưu trữ một danh sách các đỉnh đường cong (trail points) trong bộ nhớ Native dựa trên tọa độ thế giới. Khi đối tượng bị dịch chuyển từ vị trí chết cũ tới vị trí xuất hiện mới, nếu không gọi `trailRenderer.Clear()`, engine sẽ nối các điểm cũ với điểm mới, tạo ra một vệt sáng kéo dài xuyên ngang màn hình.
- **ParticleSystem:** Cần gọi `particleSystem.Clear(true)` trước khi phát lại, nếu không các hạt bụi cũ còn sót lại trong buffer sẽ nhấp nháy trên màn hình ngay frame đầu tiên.

### C. Animator & Mecanim State Machine

Animator lưu trữ trạng thái hiện tại của đồ thị State Machine ở tầng Native. Khi quái vật chết, Animator đang dừng ở node clip “Die”. Nếu chỉ `SetActive(true)` mà không ra lệnh chuyển trạng thái, Animator sẽ giữ nguyên tư thế ngã gục hoặc chạy tiếp các animation cũ. Giải pháp chuẩn là gọi `animator.Rebind()` hoặc kích hoạt `animator.Play("Spawn", 0, 0f)` ngay khi lấy ra.

---

## 3. Thủ phạm số ba: Bất đối xứng giữa OnEnable và OnDisable (Event Leak)

Đây chính là nguyên nhân giải thích cho hiện tượng: *“Tại sao con quái lấy từ Pool ra bị trúng một viên đạn nhưng nhận sát thương gấp 3 lần?”*.

Hãy nhìn vào một đoạn code rất phổ biến:

```csharp
public class BrokenEventLifecycleDemo : MonoBehaviour
{
    public static System.Action OnGlobalExplosion;

    private void OnEnable()
    {
        // Đăng ký nhận sự kiện khi xuất hiện
        OnGlobalExplosion += TakeDamage;
    }

    private void OnDestroy()
    {
        // SAI LẦM TAI HẠI: Khi dùng Pool, OnDestroy KHÔNG BAO GIỜ CHẠY!
        OnGlobalExplosion -= TakeDamage;
    }

    private void TakeDamage() { }
}
```

Khi đối tượng dùng Object Pool, nó không bao giờ bị `Destroy`. Do đó, hàm `OnDestroy()` hoàn toàn vô dụng.

Chuỗi bi kịch xảy ra như sau:

1. Lần 1 spawn: `OnEnable` chạy, đăng ký hàm `TakeDamage` lần thứ nhất vào sự kiện.
2. Quái chết, trả về Pool: `OnDestroy` không chạy, hàm `TakeDamage` **vẫn nằm nguyên trong invocation list của delegate** `OnGlobalExplosion`.
3. Lần 2 spawn: `OnEnable` chạy tiếp, đăng ký thêm một lần nữa. Lúc này danh sách ủy nhiệm có 2 con trỏ trỏ tới cùng một hàm `TakeDamage`.
4. Lần 3 spawn: Tiếp tục cộng dồn thành 3 lần.

Khi sự kiện nổ phát ra, hàm `TakeDamage` của con quái đó bị kích hoạt 3 lần liên tiếp trong cùng một frame!

### Quy tắc bất biến: Soi gương vòng đời

`OnEnable()` và `OnDisable()` phải đối xứng nhau như hình với bóng. Bất kỳ sự kiện C# nào được đăng ký `+=` trong `OnEnable()` thì **bắt buộc phải được hủy đăng ký `-=` ngay trong `OnDisable()`**.

---

## 4. Thủ phạm số bốn: Coroutine chết giữa chừng khi SetActive(false)

Một cạm bẫy cực kỳ im lặng khác đến từ cơ chế vận hành của Coroutine trong Unity.

Khi chúng ta gọi `gameObject.SetActive(false)` trên một đối tượng đang chạy Coroutine, Unity **lập tức hủy bỏ hoàn toàn Coroutine đó mà không đưa ra bất kỳ cảnh báo hay exception nào**.

Lưu ý rằng Coroutine không hề bị “tạm dừng” (pause). Nó bị triệt tiêu vĩnh viễn. Khi chúng ta bật `SetActive(true)` trở lại, Coroutine đó **không tự động chạy tiếp**.

Điều này dẫn tới một lỗi kiến trúc nghiêm trọng:

```csharp
public class InterruptedCoroutineDemo : MonoBehaviour
{
    private bool _isAttacking;
    private Collider _collider;

    private IEnumerator AttackSequenceRoutine()
    {
        _isAttacking = true;
        if (_collider != null) _collider.enabled = false;

        yield return new WaitForSeconds(1.5f);

        // NẾU OBJECT BỊ THU HỒI VỀ POOL TRONG KHOẢNG 1.5 GIÂY NÀY:
        // Toàn bộ các dòng code phía dưới sẽ VĨNH VIỄN KHÔNG CHẠY!
        if (_collider != null) _collider.enabled = true;
        _isAttacking = false;
    }
}
```

Nếu người chơi tiêu diệt con quái trong lúc nó đang thực hiện chiêu lướt (trong khoảng chờ 1.5 giây), đối tượng bị trả về Pool ngay lập tức bằng `SetActive(false)`.

Toàn bộ phần code hoàn trả trạng thái phía sau lệnh `yield return` bị ngắt quãng. Con quái quay trở lại Pool với `_collider.enabled = false` và `_isAttacking = true`. Lần sau lấy ra, nó trở thành một thực thể bất tử, không thể bị bắn trúng và không thể tấn công.

---

## Code sample thực tế: Kiến trúc Quản lý Trạng thái Pool Chuẩn Mực

Để giải quyết triệt để 4 nhóm lỗi trên trong một tựa game hành động nhập vai (Action RPG) với hệ thống quái vật tinh anh có trạng thái buff giáp, hiệu ứng lướt và hiệu ứng vệt sáng chuyển động:

Chúng ta thiết kế một component chuẩn mực `PooledEnemyController` đảm bảo:

1. Độc lập hoàn toàn giữa cache tham chiếu và reset dữ liệu.
2. Dọn dẹp sạch sẽ vận tốc vật lý và vệt sáng.
3. Đăng ký và hủy sự kiện đối xứng 100%.
4. Dập tắt coroutine và phục hồi cờ trạng thái an toàn trong `OnDisable()`.

```csharp
using System.Collections;
using UnityEngine;

public class PooledEnemyController : MonoBehaviour
{
    [SerializeField] private Rigidbody _rigidbody;
    [SerializeField] private TrailRenderer _trailRenderer;
    [SerializeField] private Collider _hitCollider;

    // Dữ liệu gameplay biến thiên
    private int _maxHealth = 100;
    private int _currentHealth;
    private bool _isDead;
    private bool _isAttacking;
    private Coroutine _attackRoutine;

    // Delegate sự kiện toàn cục minh họa
    public static System.Action<int> OnGlobalDamageAlert;

    // 1. Awake: CHỈ DÙNG ĐỂ CACHE THAM CHIẾU BẤT BIẾN
    private void Awake()
    {
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
        if (_trailRenderer == null) _trailRenderer = GetComponent<TrailRenderer>();
        if (_hitCollider == null) _hitCollider = GetComponent<Collider>();
    }

    // 2. OnEnable: BẮT ĐẦU VÒNG ĐỜI MỚI - RESET TOÀN BỘ TRẠNG THÁI GAMEPLAY
    private void OnEnable()
    {
        ResetGameplayState();

        // Đăng ký event đối xứng
        OnGlobalDamageAlert += HandleDamageAlert;
    }

    // 3. OnDisable: KẾT THÚC VÒNG ĐỜI - DỌN DẸP TUYỆT ĐỐI
    private void OnDisable()
    {
        // BẮT BUỘC: Hủy đăng ký event đối xứng để chống Event Leak
        OnGlobalDamageAlert -= HandleDamageAlert;

        // Dập tắt coroutine đang chạy dở để tránh rò rỉ logic
        if (_attackRoutine != null)
        {
            StopCoroutine(_attackRoutine);
            _attackRoutine = null;
        }

        // Đưa các cờ về trạng thái an toàn
        _isAttacking = false;
        if (_hitCollider != null)
        {
            _hitCollider.enabled = true;
        }
    }

    public void OnSpawnFromPool(Vector3 spawnPosition, int configuredHealth)
    {
        transform.position = spawnPosition;
        _maxHealth = configuredHealth;
        _currentHealth = configuredHealth;
        _isDead = false;

        // 4. RESET TẦNG NATIVE ENGINE
        if (_rigidbody != null)
        {
            _rigidbody.linearVelocity = Vector3.zero;
            _rigidbody.angularVelocity = Vector3.zero;
        }

        if (_trailRenderer != null)
        {
            _trailRenderer.Clear();
        }
    }

    private void ResetGameplayState()
    {
        _currentHealth = _maxHealth;
        _isDead = false;
        _isAttacking = false;
        if (_hitCollider != null)
        {
            _hitCollider.enabled = true;
        }
    }

    public void TriggerAttackDash()
    {
        if (!gameObject.activeInHierarchy || _isDead) return;
        _attackRoutine = StartCoroutine(AttackDashRoutine());
    }

    private IEnumerator AttackDashRoutine()
    {
        _isAttacking = true;
        if (_hitCollider != null) _hitCollider.enabled = false;

        yield return new WaitForSeconds(0.5f);

        if (_hitCollider != null) _hitCollider.enabled = true;
        _isAttacking = false;
        _attackRoutine = null;
    }

    private void HandleDamageAlert(int damage)
    {
        if (_isDead) return;

        _currentHealth -= damage;
        if (_currentHealth <= 0)
        {
            _isDead = true;
            gameObject.SetActive(false); // Trả về pool an toàn
        }
    }

    public int GetCurrentHealth() => _currentHealth;
    public bool IsDead() => _isDead;
    public bool IsAttacking() => _isAttacking;
}
```

### Kiểm chứng Kỹ thuật Tự động với NUnit

Để kiểm chứng cơ chế reset trạng thái, tính đối xứng của sự kiện và sự an toàn khi tái sử dụng đối tượng, chúng ta thiết kế một class logic hạt nhân `EnemyStateModel` có thể chạy độc lập trên bộ test NUnit:

```csharp
using NUnit.Framework;
using UnityEngine;

// Model quản lý trạng thái có thể kiểm thử độc lập
public class EnemyStateModel
{
    public int MaxHealth { get; private set; }
    public int CurrentHealth { get; private set; }
    public bool IsDead { get; private set; }
    public Vector3 Velocity { get; private set; }
    public int EventSubscriptionCount { get; private set; }

    public EnemyStateModel(int maxHealth)
    {
        MaxHealth = maxHealth;
        CurrentHealth = maxHealth;
        IsDead = false;
        Velocity = Vector3.zero;
        EventSubscriptionCount = 0;
    }

    public void OnEnable()
    {
        // Mô phỏng đăng ký sự kiện đối xứng
        EventSubscriptionCount++;
    }

    public void OnDisable()
    {
        // Mô phỏng hủy đăng ký sự kiện đối xứng
        EventSubscriptionCount--;
    }

    public void OnSpawn(int health, Vector3 initialVelocity)
    {
        MaxHealth = health;
        CurrentHealth = health;
        IsDead = false;
        Velocity = initialVelocity;
    }

    public void OnDespawn()
    {
        // Mô phỏng dọn dẹp vận tốc Native và trạng thái chết
        Velocity = Vector3.zero;
        IsDead = true;
    }

    public void TakeDamage(int damage)
    {
        if (IsDead) return;

        CurrentHealth -= damage;
        if (CurrentHealth <= 0)
        {
            CurrentHealth = 0;
            IsDead = true;
        }
    }
}

[TestFixture]
public class PoolStateResetTests
{
    [Test]
    public void RecycledEnemy_OnSpawn_ResetsHealthAndDeadFlagProperly()
    {
        var enemy = new EnemyStateModel(100);

        // Lần 1: Bị tiêu diệt hoàn toàn
        enemy.TakeDamage(150);
        Assert.IsTrue(enemy.IsDead);
        Assert.AreEqual(0, enemy.CurrentHealth);

        // Trả về pool
        enemy.OnDespawn();

        // Lần 2: Lấy từ pool ra cho đợt quái mới
        enemy.OnSpawn(health: 200, initialVelocity: Vector3.forward * 5f);

        Assert.IsFalse(enemy.IsDead);
        Assert.AreEqual(200, enemy.CurrentHealth);
        Assert.AreEqual(new Vector3(0, 0, 5), enemy.Velocity);
    }

    [Test]
    public void Despawn_WipesResidualVelocityToZero()
    {
        var enemy = new EnemyStateModel(100);
        enemy.OnSpawn(100, new Vector3(10, 0, 15));

        // Trả về pool: Vận tốc phải bị triệt tiêu hoàn toàn
        enemy.OnDespawn();

        Assert.AreEqual(Vector3.zero, enemy.Velocity);
    }

    [Test]
    public void LifecycleSymmetry_MaintainsSingleEventSubscription()
    {
        var enemy = new EnemyStateModel(100);

        // Vòng đời 1
        enemy.OnEnable();
        Assert.AreEqual(1, enemy.EventSubscriptionCount);
        enemy.OnDisable();
        Assert.AreEqual(0, enemy.EventSubscriptionCount);

        // Vòng đời 2 (Lấy lại từ Pool)
        enemy.OnEnable();
        Assert.AreEqual(1, enemy.EventSubscriptionCount); // Không bị nhân đôi lên 2!
        enemy.OnDisable();
        Assert.AreEqual(0, enemy.EventSubscriptionCount);
    }
}
```

---

## Bảng Checklist Điều tra Sự cố: Thứ tự Nghi ngờ khi Object Pool Bị Lỗi

Khi gặp bug trạng thái trong dự án, thay vì tìm kiếm mò mẫm, anh em hãy rà soát tuần tự theo 4 bước sau:

| Thứ tự kiểm tra | Thành phần nghi ngờ | Dấu hiệu nhận biết điển hình | Hành động khắc phục chuẩn |
| --- | --- | --- | --- |
| **Bước 1 (Ưu tiên cao nhất)** | Khởi tạo trong `Awake` / `Start` | Quái vừa spawn đã chết, thanh máu giữ số cũ, cờ logic bị sai ngay frame đầu tiên | Chuyển toàn bộ gán dữ liệu biến thiên sang `OnEnable()` hoặc hàm `Init()` |
| **Bước 2** | Event Leak (Lệch `OnEnable`/`OnDisable`) | Nhận sát thương gấp bội, âm thanh nổ lặp nhiều lần, trigger logic bị gọi thừa | Đặt `OnEnable` và `OnDisable` cạnh nhau, kiểm tra mọi `+=` đều có `-=` đối xứng |
| **Bước 3** | Trạng thái Native Engine | Đạn bay sai hướng, tia sáng Trail vắt ngang màn hình, Animator đơ tư thế ngã | Gọi `linearVelocity = Vector3.zero`, `trail.Clear()`, và `animator.Rebind()` |
| **Bước 4** | Coroutine đứt gãy | Mất va chạm vĩnh viễn, đơ trạng thái bất tử, không thể ra đòn ở lần spawn sau | Dập tắt Coroutine và phục hồi cờ an toàn trực tiếp bên trong `OnDisable()` |

---

## Đúc kết thực tế

Tối ưu hiệu năng bằng Object Pool thực chất là một cuộc đánh đổi kiến trúc: chúng ta đổi lấy tốc độ khung hình mượt mà bằng việc tự gánh vác trách nhiệm quản lý vòng đời đối tượng thay cho Garbage Collector và Engine.

1. **`Awake` chỉ chạy một lần:** Đừng bao giờ đặt niềm tin vào `Awake` hay `Start` để dọn dẹp trạng thái cho các đối tượng trong Pool.
2. **Đối xứng là chìa khóa:** Bật cái gì thì tắt cái đó, đăng ký ở đâu thì hủy ở đó. Sự cẩu thả trong `OnDisable` luôn trả giá bằng những lỗi rò rỉ sự kiện cực kỳ khó debug.
3. **Chăm sóc cả tầng Native:** Code C# chỉ là phần nổi của tảng băng. Rigidbody, TrailRenderer và Animator là những “kẻ lưu giữ ký ức” dai dẳng ở tầng C++ mà chúng ta luôn phải chủ động xóa sạch trước khi đưa đối tượng trở lại chiến trường.
