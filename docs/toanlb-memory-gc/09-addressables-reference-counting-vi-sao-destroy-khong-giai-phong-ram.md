---
title: "Addressables Reference Counting: Tại sao Destroy Object vẫn không thể giải phóng bộ nhớ?"
url: https://toanlb.dev/posts/addressables-reference-counting-vi-sao-destroy-khong-giai-phong-ram/
date: 2026-11-01
reading_time: "~16 phút đọc"
tags: [memory-garbage-collection, kien-truc-dependency]
---

# Addressables Reference Counting: Tại sao Destroy Object vẫn không thể giải phóng bộ nhớ?

> Nguồn: https://toanlb.dev/posts/addressables-reference-counting-vi-sao-destroy-khong-giai-phong-ram/  
> Ngày đăng: 1 Nov, 2026 • ~16 phút đọc

Trong hành trình tối ưu hóa bộ nhớ cho các dự án Unity quy mô vừa và lớn, có một nghịch lý dở khóc dở cười mà rất nhiều lập trình viên từng đối mặt.

Chúng ta vừa hoàn thành việc chuyển đổi toàn bộ hệ thống tài nguyên từ `Resources` sang `Addressables`. Cảm giác ban đầu rất hứa hẹn: game tải nhanh hơn, dung lượng bộ cài giảm mạnh nhờ đưa asset lên máy chủ CDN. Nhưng khi mở Unity Profiler lên theo dõi trên thiết bị thật, một hiện tượng kỳ lạ xuất hiện: Người chơi vừa tiêu diệt sạch sẽ hàng trăm con quái vật, toàn bộ GameObject đã biến mất khỏi màn hình, nhưng dung lượng RAM tổng của trò chơi không hề giảm dù chỉ một megabyte. Thậm chí sau vài màn chơi liên tiếp, game bắt đầu giật lag và văng ứng dụng do lỗi Out of Memory (OOM Crash).

Khi kiểm tra lại mã nguồn, anh em tự tin khẳng định: *“Tôi đã gọi hàm `Destroy(gameObject)` cho từng con quái và từng viên đạn rồi, tại sao bộ nhớ vẫn kẹt?”*.

Câu trả lời nằm ở sự va chạm giữa hai cơ chế quản lý hoàn toàn khác biệt: **Vòng đời của Scene Hierarchy** và **Hệ thống đếm tham chiếu hai tầng (Two-Tier Reference Counting) của [Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/)**.

---

## 1. Bản chất Reference Counting hai tầng trong Addressables

Khác với mô hình nạp tài nguyên truyền thống, Addressables không xem một tài nguyên là một thực thể độc lập đứng một mình. Thay vào đó, nó xây dựng một mô hình đếm tham chiếu hai tầng chặt chẽ:

```mermaid
flowchart LR
    subgraph TIER1["Tầng 1: Asset Handle"]
        direction TB
        H1["Handle 1: Prefab A\n(RefCount = 1)"]
        H2["Handle 2: Prefab A\n(RefCount = 1)"]
        SUM_A["Tổng RefCount Asset A = 2"]
        H1 --> SUM_A
        H2 --> SUM_A
    end

    subgraph TIER2["Tầng 2: AssetBundle Container"]
        direction TB
        B_SUM["Tổng RefCount Bundle = 2"]
        B_NATIVE["Native RAM (LZ4 Archive)\nChỉ Unload khi RefCount = 0"]
        B_SUM --> B_NATIVE
    end

    SUM_A -->|"Ủy quyền đếm"| B_SUM
```

### Hai tầng đếm tham chiếu vận hành như thế nào?

1. **Tầng 1 - Asset / Operation Handle RefCount:**
  - Mỗi lần chúng ta gọi `Addressables.LoadAssetAsync<T>` hoặc `Addressables.InstantiateAsync`, hệ thống sẽ tăng biến đếm `RefCount` của asset đó lên 1.
  - Nếu mã nguồn gọi nạp cùng một địa chỉ asset 5 lần ở 5 hệ thống khác nhau, Addressables chỉ nạp asset đó vào bộ nhớ đúng 1 lần duy nhất, nhưng `RefCount` của asset đó sẽ được ghi nhận là 5.
  - Mỗi lần gọi `Addressables.Release(handle)` hoặc `Addressables.ReleaseInstance(gameObject)`, `RefCount` của asset giảm đi 1.
2. **Tầng 2 - AssetBundle RefCount:**
  - Asset không tồn tại trôi nổi trong không khí; nó nằm bên trong một file nén AssetBundle.
  - Khi `RefCount` của một asset tăng lên, `RefCount` của AssetBundle chứa nó cũng tăng lên tương ứng.
  - Khi `RefCount` của một asset giảm về 0, asset đó **mới chỉ đủ điều kiện để dỡ bỏ**. Nhưng bộ nhớ Native RAM chỉ thực sự được giải phóng khi **tất cả các asset nằm trong cùng một Bundle đều có RefCount chạm mốc 0**.

---

## 2. Vì sao Destroy(gameObject) không thể giải phóng bộ nhớ?

Để hiểu tại sao `Destroy(gameObject)` lại thất bại trong việc giải phóng RAM Addressables, chúng ta cần phân định rành mạch hai khái niệm thường bị đánh đồng: **Scene Instance** và **Source Native Asset**.

```mermaid
flowchart LR
    subgraph SCENE["Scene Hierarchy (C# / C++ Managed Shell)"]
        direction TB
        GO["GameObject Instance\n(Transform, MeshFilter, Collider)"]
        ACT["Gọi Destroy(gameObject)"]
        GO -->|"Hủy khỏi Scene"| ACT
    end

    subgraph ENGINE["Addressables Engine (Native RAM)"]
        direction TB
        REF["Addressables RefCount Tracker\n(Hoàn toàn KHÔNG nhận tín hiệu!)"]
        BUNDLE["Source Prefab, Texture, Mesh\n(Tiếp tục kẹt cứng trên RAM)"]
        REF -->|"Neo giữ"| BUNDLE
    end

    ACT -.->|"Không liên lạc được"| REF
```

### Bi kịch mất liên lạc giữa Scene và Addressables Provider

Khi chúng ta sinh ra một vật thể bằng `Addressables.InstantiateAsync("EnemyPrefab")`:

1. **Source Asset:** Unity nạp file Prefab gốc, Texture, Material và Mesh từ AssetBundle lên Native RAM. Biến đếm `RefCount` của Prefab và Bundle tăng lên 1.
2. **Scene Instance:** Unity sao chép (clone) một GameObject mới vào Scene Hierarchy hiện tại để nhân vật hiển thị và chạy script gameplay.

Khi con quái vật bị tiêu diệt, nếu lập trình viên gọi lệnh quen tay: `Destroy(enemyInstance);`

Những gì thực sự xảy ra bên dưới:

- Unity chỉ gỡ bỏ `GameObject` và các component của nó ra khỏi Scene Hierarchy.
- **Hệ thống Addressables hoàn toàn không nhận được bất kỳ tín hiệu nào!** Biến đếm `RefCount` của Prefab gốc và Bundle chứa nó vẫn giữ nguyên giá trị cũ.
- Addressables tin rằng gameplay vẫn đang sử dụng Prefab đó, vì vậy nó kiên quyết bảo vệ và giữ trọn vẹn Prefab, Texture 2K, Mesh và AssetBundle nằm nguyên vị trí trên Native RAM.

 Note

Có một chi tiết kỹ thuật thú vị: Các instance sinh ra từ `InstantiateAsync` được Addressables theo dõi ngầm thông qua một Scene Provider nội bộ của Addressables. Khi chuyển Scene, Addressables sẽ tự động dọn dẹp các instance còn sót lại. Tuy nhiên, với các thể loại game chơi dài trên một Scene duy nhất (như Open World, Roguelike, Endless Runner, Auto Battler) hoặc các đối tượng được đưa vào `DontDestroyOnLoad`, việc asset bị kẹt cho đến lần đổi Scene kế tiếp hoàn toàn tương đương với một ổ memory leak vĩnh viễn!

### Giải pháp chuẩn mực: Addressables.ReleaseInstance

Thay vì gọi `Destroy`, bắt buộc phải thu hồi đối tượng thông qua API chuyên trách của Addressables: `Addressables.ReleaseInstance(enemyInstance);`

Hàm này thực hiện đồng thời hai nhiệm vụ quan trọng:

1. Gỡ bỏ và tiêu hủy GameObject trên Scene Hierarchy tương tự như `Object.Destroy`.
2. Gửi thông điệp giảm chính xác biến đếm `RefCount` của Prefab và AssetBundle trong hệ thống Addressables, mở đường cho việc dỡ bỏ RAM khi không còn ai sử dụng.

---

## 3. Cạm bẫy “Bắt con tin bộ nhớ” ở cấp Bundle (Memory Hostage)

Ngay cả khi toàn bộ đội ngũ lập trình đều tuân thủ nghiêm ngặt việc gọi `Release` và `ReleaseInstance`, dự án vẫn có thể đối mặt với hiện tượng bộ nhớ không bao giờ hạ xuống.

Đó là lúc dự án đã rơi vào cạm bẫy **“Bắt con tin bộ nhớ” (Memory Hostage Trap)** do phân chia Group sai lầm.

```mermaid
flowchart LR
    subgraph BUNDLE["Group UI: ui_shared.bundle"]
        direction TB
        A1["Asset 1: ShopAtlas (4MB)\nPopup Shop đã đóng -> RefCount = 0"]
        A2["Asset 2: CoinIcon (15KB)\nHiển thị trên HUD -> RefCount = 1"]
        SUM["Tổng RefCount Bundle = 1\n(Bundle vẫn Active)"]
        A1 --> SUM
        A2 --> SUM
    end

    RAM["Native RAM\nVẫn giam cầm trọn vẹn ~4.02MB\nShopAtlas bị bắt làm con tin!"]

    SUM -->|"Khóa chặt"| RAM
```

### Kịch bản kinh điển: Icon đồng xu 15KB giam cầm Sprite Atlas 4MB

Hãy quan sát một sai lầm cực kỳ phổ biến trong các dự án thực tế:

- Đội ngũ phát triển tạo một [Addressables Group](https://toanlb.dev/posts/chia-addressables-group-hot-update-dlc-liveops/) duy nhất đặt tên là `UI_Assets` và để chế độ đóng gói mặc định `Bundle Mode: Pack Together`.
- Trong Group này chứa:
  1. Một tấm Sprite Atlas độ phân giải 2048x2048 nặng 4MB chứa toàn bộ hình ảnh trang bị của giao diện Cửa hàng (Shop).
  2. Một icon đồng tiền vàng nhỏ kích thước 32x32 nặng 15KB hiển thị số dư người chơi trên thanh HUD sảnh chính.
- Khi người chơi mở Shop rồi đóng lại, hệ thống gameplay gọi `Addressables.Release` cho Sprite Atlas của Shop. `RefCount` của tấm ảnh 4MB đã về đúng bằng 0.
- Thế nhưng, thanh HUD sảnh chính vẫn đang hoạt động và tiếp tục hiển thị icon đồng tiền vàng (`RefCount = 1`).
- **Hậu quả kỹ thuật:** Vì icon đồng tiền vàng vẫn còn sống, `RefCount` của gói `ui_shared.bundle` vẫn lớn hơn 0. Do engine Unity không thể dỡ bỏ một phần nhỏ của file archive, **toàn bộ 4MB của tấm Sprite Atlas Shop tiếp tục bị bắt làm con tin và nằm lì trên Native RAM suốt cả buổi chơi!**

Nhiều người sẽ thắc mắc: *“Tại sao không gọi `Resources.UnloadUnusedAssets()` để dọn?”*.
 Về bản chất cấp thấp của Unity Engine, khi một AssetBundle đang active, bảng asset table nội bộ trong C++ Core của Bundle vẫn duy trì con trỏ trực tiếp tới đối tượng `Texture2D` của ShopAtlas. Khi hàm `Resources.UnloadUnusedAssets()` quét bộ nhớ, nó nhận thấy asset này vẫn thuộc quyền sở hữu của một AssetBundle đang sống, vì vậy engine **kiên quyết từ chối dỡ bỏ**! Vùng nhớ Native RAM khổng lồ của tấm ảnh vì thế tiếp tục bị giam cầm cho đến khi cả Bundle được giải phóng bằng `AssetBundle.Unload(true)`.

Chỉ vì một icon 15KB sống dai, một tài nguyên nặng gấp gần 300 lần bị giam cầm vĩnh viễn ngoài ý muốn.

---

## 4. Kiến trúc kết hợp: Addressables và Object Pool

Một phản xạ sai lầm khác khi chuyển sang Addressables là cố gắng gọi `Addressables.InstantiateAsync` và `Addressables.ReleaseInstance` cho mọi vật thể trong game, kể cả đạn bay và hiệu ứng nổ.

Nếu một khẩu súng máy bắn 20 viên đạn mỗi giây, việc gọi `InstantiateAsync` liên tục sẽ tạo ra áp lực khổng lồ:

- Hàng chục tác vụ async được cấp phát trên [Managed Heap](https://toanlb.dev/posts/tai-sao-gc-da-thu-gom-nhung-ram-khong-giam-heap-fragmentation/), gây rác GC liên tục.
- Hệ thống theo dõi handle của Addressables phải cập nhật sổ đếm hàng trăm lần mỗi giây, làm nghẽn CPU luồng chính.

### Công thức chuẩn mực: Load Prefab 1 lần + Object Pool thông thường

Để vừa tận dụng khả năng đóng gói từ xa của Addressables, vừa giữ vững tốc độ khung hình 60 FPS mượt mà cho các vật thể sinh hủy liên tục, chúng ta kết hợp theo mô hình 3 bước:

1. **Nạp Template 1 lần:** Dùng `Addressables.LoadAssetAsync<GameObject>` để nạp Prefab gốc vào bộ nhớ. Lúc này RefCount chỉ tăng đúng 1 lần cho bản thân Prefab đó.
2. **Nhân bản qua Pool:** Khởi tạo `ObjectPool<GameObject>` thông thường. Mỗi khi cần đạn, Pool sẽ gọi `Object.Instantiate(cachedPrefab)`. Các instance này là bản sao thuần túy trong Scene, **hoàn toàn không làm tăng RefCount của Addressables**.
3. **Quy trình dỡ bỏ an toàn:** Khi chuyển màn chơi, dọn sạch toàn bộ instance trong Pool trước, sau đó mới gọi `Addressables.Release` cho handle của Prefab gốc.

```mermaid
flowchart LR
    subgraph ADDR["Hệ thống Addressables"]
        direction TB
        H["AsyncOperationHandle\n(Theo dõi vòng đời)"]
        P["Prefab gốc: PlasmaBullet\n(RefCount = 1)"]
        H --> P
    end

    subgraph POOL["Local Object Pool (In-Memory)"]
        direction TB
        MGR["ObjectPool: Quản lý tái sử dụng"]
        INST1["Bullet Instance #1"]
        INST2["Bullet Instance #2"]
        INST3["Bullet Instance #3"]
        MGR --> INST1 & INST2 & INST3
    end

    P -->|"Object.Instantiate thuần C#"| MGR
```

---

## 5. Code minh họa: Từ Pool kết hợp đến Bộ mô phỏng Reference Counting

### Code mẫu Production: Spawner kết hợp Addressables và UnityEngine.Pool

Dưới đây là một triển khai hoàn chỉnh cho hệ thống bắn đạn trong game Action RPG, minh họa quy trình nạp template bất đồng bộ, cấp phát qua `ObjectPool`, và dọn dẹp sạch sẽ vòng đời:

```csharp
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.Pool;

public class AddressablePooledSpawner : MonoBehaviour
{
    [SerializeField] private string _bulletAddress = "Weapons/PlasmaBullet";
    private AsyncOperationHandle<GameObject> _prefabHandle;
    private GameObject _cachedPrefab;
    private ObjectPool<GameObject> _bulletPool;
    private bool _isInitialized;
    private bool _isInitializing;

    public async Task InitializePoolAsync(int defaultCapacity = 20, int maxPoolSize = 100)
    {
        // Chống gọi nạp song song (Re-entrancy Guard)
        if (_isInitialized || _isInitializing) return;
        _isInitializing = true;

        // 1. Nạp Prefab template 1 lần duy nhất qua Addressables
        _prefabHandle = Addressables.LoadAssetAsync<GameObject>(_bulletAddress);
        _cachedPrefab = await _prefabHandle.Task;

        if (_cachedPrefab == null)
        {
            Debug.LogError($"Không thể nạp Prefab từ địa chỉ: {_bulletAddress}");
            if (_prefabHandle.IsValid())
            {
                Addressables.Release(_prefabHandle);
            }
            _isInitializing = false;
            return;
        }

        // 2. Khởi tạo Object Pool thông thường cho các instance trong Scene
        _bulletPool = new ObjectPool<GameObject>(
            createFunc: () => Instantiate(_cachedPrefab),
            actionOnGet: bullet => bullet.SetActive(true),
            actionOnRelease: bullet => bullet.SetActive(false),
            actionOnDestroy: bullet => Destroy(bullet),
            collectionCheck: false,
            defaultCapacity: defaultCapacity,
            maxSize: maxPoolSize
        );

        _isInitialized = true;
        _isInitializing = false;
    }

    public GameObject SpawnBullet()
    {
        if (!_isInitialized || _bulletPool == null) return null;
        return _bulletPool.Get();
    }

    public void DespawnBullet(GameObject bullet)
    {
        if (_bulletPool == null || bullet == null) return;
        _bulletPool.Release(bullet);
    }

    public void DisposePool()
    {
        if (!_isInitialized) return;

        // BẮT BUỘC: Dọn dẹp toàn bộ instance trong Scene trước
        // Lưu ý: Các instance đang bay ngoài Scene cần được thu hồi hoặc tiêu hủy trước khi clear pool
        _bulletPool?.Clear();
        _bulletPool = null;

        // Sau đó mới giải phóng bản thân Prefab gốc khỏi Addressables
        if (_prefabHandle.IsValid())
        {
            Addressables.Release(_prefabHandle);
        }

        _cachedPrefab = null;
        _isInitialized = false;
    }

    private void OnDestroy()
    {
        DisposePool();
    }
}
```

### Bộ mô phỏng Pure C#: Kiểm chứng hành vi Destroy vs ReleaseInstance bằng Unit Test

 Note

Bộ code mô phỏng dưới đây được thiết kế bằng Pure C# nhằm mổ xẻ rành mạch cơ chế hai tầng của hệ thống Reference Counting. Nó giúp chúng ta viết Unit Test để chứng minh bằng số liệu cụ thể: Vì sao `Destroy` không làm giảm RefCount, và vì sao một asset nhỏ có thể bắt con tin cả một Bundle nặng.

```csharp
public class MockAddressableBundle
{
    public string BundleName { get; }
    public int ReferenceCount { get; private set; }
    public bool IsLoadedInMemory => ReferenceCount > 0;

    public MockAddressableBundle(string name)
    {
        BundleName = name;
        ReferenceCount = 0;
    }

    public void Retain() => ReferenceCount++;
    public void Release()
    {
        if (ReferenceCount <= 0)
            throw new InvalidOperationException($"Bundle '{BundleName}' đã có ReferenceCount = 0.");
        ReferenceCount--;
    }
}

public class MockAddressableAsset
{
    public string Address { get; }
    public MockAddressableBundle Bundle { get; }
    public int ReferenceCount { get; private set; }
    public int SizeBytes { get; }

    public MockAddressableAsset(string address, MockAddressableBundle bundle, int sizeBytes)
    {
        Address = address;
        Bundle = bundle;
        SizeBytes = sizeBytes;
        ReferenceCount = 0;
    }

    public void Retain()
    {
        ReferenceCount++;
        Bundle.Retain();
    }

    public void Release()
    {
        if (ReferenceCount <= 0)
            throw new InvalidOperationException($"Asset '{Address}' đã có ReferenceCount = 0.");
        ReferenceCount--;
        Bundle.Release();
    }
}

public class MockSceneInstance
{
    public int InstanceId { get; }
    public MockAddressableAsset SourceAsset { get; }
    public bool IsActiveInHierarchy { get; private set; }

    public MockSceneInstance(int instanceId, MockAddressableAsset sourceAsset)
    {
        InstanceId = instanceId;
        SourceAsset = sourceAsset;
        IsActiveInHierarchy = true;
    }

    public void SimulateSceneDestroy()
    {
        IsActiveInHierarchy = false;
    }
}

public class AddressableSimulationEngine
{
    private readonly Dictionary<string, MockAddressableBundle> _bundles = new();
    private readonly Dictionary<string, MockAddressableAsset> _assets = new();
    private readonly Dictionary<int, MockSceneInstance> _trackedInstances = new();
    private int _nextInstanceId = 1;

    public void RegisterAsset(string address, string bundleName, int sizeBytes)
    {
        if (!_bundles.TryGetValue(bundleName, out var bundle))
        {
            bundle = new MockAddressableBundle(bundleName);
            _bundles[bundleName] = bundle;
        }

        _assets[address] = new MockAddressableAsset(address, bundle, sizeBytes);
    }

    public MockAddressableAsset LoadAsset(string address)
    {
        if (!_assets.TryGetValue(address, out var asset))
            throw new KeyNotFoundException($"Không tìm thấy asset: {address}");

        asset.Retain();
        return asset;
    }

    public void ReleaseAsset(string address)
    {
        if (!_assets.TryGetValue(address, out var asset))
            throw new KeyNotFoundException($"Không tìm thấy asset: {address}");

        asset.Release();
    }

    public MockSceneInstance Instantiate(string address)
    {
        var asset = LoadAsset(address);
        var instance = new MockSceneInstance(_nextInstanceId++, asset);
        _trackedInstances[instance.InstanceId] = instance;
        return instance;
    }

    // Mô phỏng hàm UnityEngine.Object.Destroy(gameObject)
    public void NaiveObjectDestroy(MockSceneInstance instance)
    {
        if (instance == null) return;
        // Chỉ gỡ khỏi scene hierarchy, hoàn toàn không đụng tới RefCount của Addressables
        instance.SimulateSceneDestroy();
    }

    // Mô phỏng hàm Addressables.ReleaseInstance(gameObject)
    public void AddressablesReleaseInstance(MockSceneInstance instance)
    {
        if (instance == null) return;
        if (!_trackedInstances.ContainsKey(instance.InstanceId))
            throw new InvalidOperationException("Instance không tồn tại hoặc đã được giải phóng trước đó.");

        // 1. Hủy GameObject trên scene
        instance.SimulateSceneDestroy();
        _trackedInstances.Remove(instance.InstanceId);

        // 2. Giảm RefCount của Asset và Bundle
        instance.SourceAsset.Release();
    }

    public MockAddressableBundle GetBundle(string bundleName) => _bundles[bundleName];
    public MockAddressableAsset GetAsset(string address) => _assets[address];
}

[TestFixture]
public class AddressableReferenceCountingTests
{
    private AddressableSimulationEngine _engine;

    [SetUp]
    public void SetUp()
    {
        _engine = new AddressableSimulationEngine();
        // Bundle "ui_shared_bundle" chứa cả Sprite Atlas Shop (4MB) lẫn Icon Coin (20KB)
        _engine.RegisterAsset("UI/ShopAtlas", "ui_shared_bundle", 4 * 1024 * 1024);
        _engine.RegisterAsset("UI/CoinIcon", "ui_shared_bundle", 20 * 1024);

        // Bundle độc lập "bullet_bundle"
        _engine.RegisterAsset("Weapons/PlasmaBullet", "bullet_bundle", 500 * 1024);
    }

    [Test]
    public void Instantiate_IncrementsAssetAndBundleRefCount()
    {
        var instance = _engine.Instantiate("Weapons/PlasmaBullet");

        Assert.IsNotNull(instance);
        Assert.IsTrue(instance.IsActiveInHierarchy);

        var asset = _engine.GetAsset("Weapons/PlasmaBullet");
        var bundle = _engine.GetBundle("bullet_bundle");

        Assert.AreEqual(1, asset.ReferenceCount);
        Assert.AreEqual(1, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory);
    }

    [Test]
    public void NaiveObjectDestroy_LeavesRefCountUnchanged_AndBundlePinnedInMemory()
    {
        var instance = _engine.Instantiate("Weapons/PlasmaBullet");

        // Gọi Destroy trực tiếp kiểu cũ
        _engine.NaiveObjectDestroy(instance);

        // Minh chứng cho lỗi: GameObject đã bị hủy khỏi scene
        Assert.IsFalse(instance.IsActiveInHierarchy);

        // Nhưng RefCount của Asset và Bundle vẫn là 1, Bundle vẫn neo giữ trên RAM
        var asset = _engine.GetAsset("Weapons/PlasmaBullet");
        var bundle = _engine.GetBundle("bullet_bundle");

        Assert.AreEqual(1, asset.ReferenceCount, "Asset RefCount không hề giảm khi chỉ gọi Destroy.");
        Assert.AreEqual(1, bundle.ReferenceCount, "Bundle RefCount vẫn kẹt ở 1.");
        Assert.IsTrue(bundle.IsLoadedInMemory, "Bundle vẫn bị khóa cứng trên RAM Native.");
    }

    [Test]
    public void AddressablesReleaseInstance_DecrementsRefCount_AndUnloadsBundleWhenZero()
    {
        var instance = _engine.Instantiate("Weapons/PlasmaBullet");

        // Thu hồi đúng chuẩn bằng ReleaseInstance
        _engine.AddressablesReleaseInstance(instance);

        Assert.IsFalse(instance.IsActiveInHierarchy);

        var asset = _engine.GetAsset("Weapons/PlasmaBullet");
        var bundle = _engine.GetBundle("bullet_bundle");

        Assert.AreEqual(0, asset.ReferenceCount);
        Assert.AreEqual(0, bundle.ReferenceCount);
        Assert.IsFalse(bundle.IsLoadedInMemory, "Bundle phải được giải phóng khi RefCount về 0.");
    }

    [Test]
    public void MemoryHostage_ReleasingShopAtlas_DoesNotUnloadBundleIfCoinIconStillActive()
    {
        // 1. Sảnh HUD nạp Icon đồng xu (sống xuyên suốt)
        var coinIcon = _engine.LoadAsset("UI/CoinIcon");

        // 2. Mở popup Shop, nạp Atlas nặng 4MB trong cùng bundle
        var shopAtlas = _engine.LoadAsset("UI/ShopAtlas");

        var bundle = _engine.GetBundle("ui_shared_bundle");
        Assert.AreEqual(2, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory);

        // 3. Đóng Shop, giải phóng ShopAtlas (RefCount về 0)
        _engine.ReleaseAsset("UI/ShopAtlas");
        Assert.AreEqual(0, shopAtlas.ReferenceCount, "Atlas của Shop đã được release hoàn toàn.");

        // MINH CHỨNG CHO BẪY BẮT CON TIN:
        // Dù ShopAtlas đã về 0, nhưng vì CoinIcon trên HUD vẫn còn dùng, bundle UI vẫn sống
        Assert.AreEqual(1, bundle.ReferenceCount);
        Assert.IsTrue(bundle.IsLoadedInMemory, "Toàn bộ 4MB của ShopAtlas vẫn bị giam cầm trên RAM!");

        // 4. Chỉ khi icon đồng xu cuối cùng được giải phóng, bundle mới được dỡ bỏ
        _engine.ReleaseAsset("UI/CoinIcon");
        Assert.AreEqual(0, bundle.ReferenceCount);
        Assert.IsFalse(bundle.IsLoadedInMemory, "Bundle chỉ được dỡ khi mọi asset bên trong đều về 0.");
    }

    [Test]
    public void DoubleRelease_ThrowsInvalidOperationException()
    {
        var instance = _engine.Instantiate("Weapons/PlasmaBullet");
        _engine.AddressablesReleaseInstance(instance);

        // Kiểm tra cơ chế phòng vệ chống lỗi double release
        Assert.Throws<InvalidOperationException>(() =>
        {
            _engine.AddressablesReleaseInstance(instance);
        });
    }
}
```

---

## 6. Cách soi “Con tin bộ nhớ” bằng Addressables Profiler Module

Trong quá khứ, cộng đồng thường quen dùng cửa sổ `Addressables Event Viewer`. Tuy nhiên, **từ phiên bản Addressables 2.0 (và trên Unity 6), Event Viewer đã chính thức bị khai tử**.

Để truy vết chính xác các asset đang bị bắt làm con tin trong dự án hiện đại, chúng ta sử dụng **Addressables Profiler Module** tích hợp sẵn trong Unity:

1. **Kích hoạt module Profiler:**
  - Mở menu `Window > Analysis > Profiler`.
  - Bấm vào mục `Profiler Modules` ở góc trên bên trái, đánh dấu tích chọn `Addressable Assets`.
2. **Hai điều kiện bắt buộc để dữ liệu hiển thị:**
  - Trong cửa sổ `Addressables Groups`, mở `Tools > Preferences`, đảm bảo tùy chọn **Debug Build Layout** đã được bật.
  - Khi chạy Play Mode, trường `Play Mode Script` phải chọn là **Use Existing Build** (hoặc `Simulate Groups`). Chế độ `Use Asset Database` sẽ bỏ qua toàn bộ cơ chế mô phỏng bundle.
3. **Bật chế độ hiển thị “Assets not loaded”:**
  - Trong bảng hiển thị của Addressable Profiler Module, bật tùy chọn `Assets not loaded`.
  - Tại đây, Profiler sẽ liệt kê danh sách những asset đang nằm trong các Bundle đang mở trên RAM nhưng bản thân asset đó có `RefCount = 0`.
  - **Đây chính là danh sách các con tin bộ nhớ!** Nếu thấy một Sprite Atlas 4MB hay một AudioClip dài nằm trong danh sách này, hãy xem xét ngay việc tách nó sang một Addressables Group độc lập.

---

## 7. Bảng so sánh Trade-off giữa các chiến lược quản lý vòng đời

| Phương pháp thu hồi | Tác động lên Scene | Tác động lên RefCount | Hành vi Native RAM | Trường hợp sử dụng tối ưu |
| --- | --- | --- | --- | --- |
| **Object.Destroy** | Xóa GameObject ngay lập tức | Hoàn toàn không giảm RefCount | Giữ nguyên Bundle trong RAM | Chỉ dùng cho object thuần không qua Addressables |
| **Addressables.ReleaseInstance** | Xóa GameObject ngay lập tức | Giảm RefCount của Asset & Bundle | Giải phóng Bundle khi RefCount về 0 | Object sinh đơn lẻ từ InstantiateAsync (Boss, Map) |
| **Hybrid: LoadAsset + Pool** | Ẩn/Hiện GameObject qua SetActive | Giữ RefCount = 1 cho Prefab mẫu | Cố định RAM Prefab, 0 byte rác GC | Đạn, quái vật thường, vfx xuất hiện liên tục |
| **Tách Group theo Vòng đời** | Không ảnh hưởng runtime logic | Độc lập hóa RefCount từng tính năng | Tránh triệt để bẫy bắt con tin | Phân tách UI HUD, UI Shop, và Cutscene bối cảnh |

---

## 8. Đúc kết thực tế khi vận hành dự án

- **Nguyên tắc đối xứng (Symmetry Principle):** Nạp bằng phương thức nào thì giải phóng bằng phương thức đối ứng đó. Nếu gọi `LoadAssetAsync`, hãy giải phóng bằng `Release(handle)`. Nếu gọi `InstantiateAsync`, bắt buộc giải phóng bằng `ReleaseInstance(gameObject)`. Tuyệt đối không dùng `Destroy` cho đối tượng sinh ra từ `InstantiateAsync`.
- **Đừng lạm dụng InstantiateAsync cho vật thể xuất hiện tần suất cao:** Với đạn, quái lính, hay số nhảy sát thương, hãy nạp Prefab một lần bằng `LoadAssetAsync` và ủy quyền sinh hủy cho `ObjectPool`.
- **Nhóm theo Vòng đời thay vì nhóm theo Thể loại:** Đừng tạo một Group khổng lồ tên là “Tất cả UI” hay “Tất cả Âm thanh”. Hãy nhóm theo quy tắc: *“Những gì xuất hiện cùng nhau và biến mất cùng nhau thì đóng gói chung một Bundle”*.
- **Chủ động săn lùng con tin bộ nhớ:** Định kỳ trước mỗi đợt phát hành, hãy mở Addressable Profiler Module để rà soát các asset chưa được tải nhưng bundle chứa nó vẫn đang bị neo giữ trên RAM.
