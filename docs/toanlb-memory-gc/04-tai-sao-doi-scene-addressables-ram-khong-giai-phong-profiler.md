---
title: "Tại sao đổi Scene bằng Addressables mà RAM không giảm? Quy trình truy vết rò rỉ trên Profiler"
url: https://toanlb.dev/posts/tai-sao-doi-scene-addressables-ram-khong-giai-phong-profiler/
date: 2026-11-01
reading_time: "~15 phút đọc"
tags: [memory-garbage-collection, kien-truc-dependency]
---

# Tại sao đổi Scene bằng Addressables mà RAM không giảm? Quy trình truy vết rò rỉ trên Profiler

> Nguồn: https://toanlb.dev/posts/tai-sao-doi-scene-addressables-ram-khong-giai-phong-profiler/  
> Ngày đăng: 1 Nov, 2026 • ~15 phút đọc

Khi làm game với Unity theo cách truyền thống, hầu như ai trong chúng ta cũng mang theo một niềm tin vững chắc: *“Chỉ cần gọi `SceneManager.LoadScene(..., LoadSceneMode.Single)`, toàn bộ rác và asset của màn chơi cũ sẽ tự động được dọn sạch”*.

Niềm tin đó từng rất đúng. Bởi vì trong cơ chế cũ của Unity, khi tải một Scene mới ở chế độ `Single`, engine sẽ tự động hủy các GameObject thuộc Scene cũ, đồng thời gọi ngầm hàm `Resources.UnloadUnusedAssets()` để thu hồi các asset không còn ai tham chiếu tới.

Thế nhưng, khi dự án chuyển giao sang `Addressables`, niềm tin này lập tức bị sụp đổ.

Người chơi vừa đánh xong một trận hầm ngục căng thẳng, chuyển Scene quay trở lại màn hình sảnh chính (Main Menu). Mắt nhìn vào cửa sổ Hierarchy thấy sạch bóng, chỉ còn đúng vài nút bấm giao diện của màn sảnh. Nhưng khi cắm cáp kết nối thiết bị thật với Unity Profiler, một thực tế phũ phàng hiện ra: **Dung lượng Native Memory vẫn đứng im bất động ở mức hàng trăm megabyte**. Hàng loạt Texture 2K, Model 3D của quái vật và các gói AssetBundle của màn chơi trước vẫn lì lợm chiếm dụng bộ nhớ, để rồi sau 3-4 lần đổi màn, ứng dụng bị hệ điều hành đóng băng và văng ra ngoài vì lỗi OOM Crash.

Tại sao đổi Scene rồi mà RAM Native vẫn không hề giảm? Đâu là ranh giới kỹ thuật giữa vòng đời của Scene và vòng đời của [Addressables](https://toanlb.dev/posts/resources-assetbundle-sang-addressables-thay-doi-cong-cu-hay-tu-duy/) Handle?

Trường hợp này thuộc nhóm sự cố bộ nhớ native. [Cẩm nang quản lý bộ nhớ Unity](https://toanlb.dev/tags/memory-garbage-collection/) có các hướng chẩn đoán riêng cho GC Alloc và GC Spike.

---

## 1. Sự phân ly vòng đời: Scene Hierarchy vs AsyncOperationHandle

Nguyên nhân cốt lõi khiến bộ nhớ không giảm nằm ở việc lập trình viên đã đánh đồng **Vòng đời của Scene** với **Vòng đời của Handle trong Addressables**.

Đây là hai hệ thống quản lý hoàn toàn độc lập và tách rời nhau bên dưới engine:

```mermaid
flowchart LR
    subgraph SCENE["1. Vòng đời Scene Hierarchy"]
        direction TB
        S1["Scene Gameplay Active"]
        S2["Đổi Scene: LoadSceneMode.Single"]
        S3["Toàn bộ GameObject bị Destroy"]
        S1 --> S2 --> S3
    end

    subgraph ADDR["2. Vòng đời Addressables Engine"]
        direction TB
        H1["LoadAssetAsync: RefCount >= 1"]
        H2["Component bị Destroy mất dấu"]
        H3["Handle mồ côi: RefCount giữ nguyên"]
        H1 --> H2 --> H3
    end

    subgraph NATIVE["3. Native RAM"]
        direction TB
        RAM1["AssetBundle C++ Container"]
        RAM2["Texture2D & Model 3D"]
        RAM3["Bộ nhớ neo giữ vĩnh viễn"]
        RAM1 --> RAM2 --> RAM3
    end

    S3 -.->|"Không hề gửi tín hiệu"| H2
    H3 -->|"Giữ RefCount > 0"| RAM1
```

### Bản thân Scene thì dọn đúng, nhưng Asset nạp lẻ thì không

Khi chúng ta nạp một Scene thông qua Addressables bằng phương thức: `Addressables.LoadSceneAsync("DungeonScene", LoadSceneMode.Single);`

Hệ thống Addressables sẽ tự động quản lý vòng đời của bản thân file Scene đó:

- Khi chuyển sang một Scene mới ở chế độ `Single`, Addressables sẽ tự động đóng Scene cũ và giảm biến đếm `RefCount` của file Scene đó.
- Gói bundle chứa file `.unity` của Scene cũ sẽ được giải phóng hoàn toàn khỏi RAM đúng như mong đợi.

 Warning

Nếu cần dỡ Scene thủ công, bắt buộc phải dùng hàm `Addressables.UnloadSceneAsync(sceneHandle)`. Tuyệt đối không được gọi `Addressables.Release(sceneHandle)` trực tiếp lên handle của Scene. Việc gọi `Release` cộc lốc sẽ cắt đứt luồng theo dõi của engine ngay khi Scene đang dọn dở, dẫn đến lỗi shader bị tím, texture bị đen hoặc lỗi crash render ngay tại thời điểm chuyển cảnh!

Điểm mấu chốt nằm ở chỗ: **Các asset nạp riêng lẻ bên trong Scene thông qua `Addressables.LoadAssetAsync<T>` hoàn toàn không gắn liền với Scene đó!**

Khi một script vũ khí, âm thanh hay hiệu ứng gọi `LoadAssetAsync`, nó nhận về một `AsyncOperationHandle`. Handle này được lưu trong một biến nội bộ của component.
 Khi Scene bị dỡ bỏ, engine Unity sẽ tiêu hủy `MonoBehaviour` đó. Nhưng **Addressables không hề hay biết rằng component đó đã chết!**
 Biến đếm `RefCount` của asset đó vẫn nằm nguyên vẹn trong sổ cái nội bộ của Addressables. Chừng nào chưa có dòng code nào gọi `Addressables.Release(handle)`, hệ thống vẫn đinh ninh rằng gameplay đang sử dụng tài nguyên, và toàn bộ gói AssetBundle chứa nó tiếp tục bị neo giữ trên Native RAM.

---

## 2. Hai đại nghi phạm hàng đầu làm kẹt Native RAM khi đổi Scene

Khi nhìn vào biểu đồ Profiler thấy RAM không giảm sau khi đổi Scene, đừng vội mở từng file script để đoán mò. Hãy truy xét thẳng vào hai “nghi phạm” kinh điển sau:

### Nghi phạm 1: Lệnh `LoadAssetAsync` rải rác không được Release khi Component chết

Trong quá trình phát triển tính năng, các lập trình viên thường gọi nạp tài nguyên trực tiếp trong các hàm `Awake` hoặc `Start` của từng component riêng lẻ:

- Script `BossVoice` gọi nạp file âm thanh gầm rú.
- Script `SkillFx` gọi nạp Prefab hiệu ứng ánh sáng.
- Script `MinimapIcon` gọi nạp Sprite icon quái vật.

Khi người chơi kết thúc màn chơi và đổi Scene, toàn bộ các GameObject chứa những script này bị tiêu hủy. Nhưng vì không có hàm `OnDestroy` nào gọi `Addressables.Release`, các handle này trở thành những **Handle mồ côi (Orphaned Handles)**.

Và như chúng ta đã mổ xẻ ở bài trước về *Bẫy bắt con tin (Hostage Trap)*: Chỉ cần một handle âm thanh vài chục kilobyte bị bỏ quên trong bundle, toàn bộ file AssetBundle chứa Texture 2K và Model 3D nặng 50MB của màn chơi đó sẽ bị giữ lại trọn vẹn trên Native RAM! Important

**Điểm khác biệt sống còn giữa `LoadAssetAsync` và `InstantiateAsync`:** Các instance sinh ra từ `Addressables.InstantiateAsync` (với tùy chọn mặc định `trackHandle = true`) được Addressables tự động theo dõi và tự động release khi Scene bị dỡ bỏ. Tuy nhiên, nó chỉ an toàn khi instance sống trọn vẹn theo Scene và không bị hủy tùy tiện bằng `Object.Destroy` thủ công trong lúc chơi, hoặc bị chuyển vào `DontDestroyOnLoad`. Do đó, khi đổi Scene xong mà RAM không giảm, **nghi phạm số một luôn luôn là `LoadAssetAsync` bị bỏ quên, chứ không phải `InstantiateAsync`!**

### Nghi phạm 2: Zombie Retention bởi các Persistent Object (DontDestroyOnLoad & Static)

Nghi phạm thứ hai nguy hiểm không kém là các đối tượng sống xuyên Scene:

- Một [Singleton](https://toanlb.dev/posts/tai-sao-du-an-lon-han-che-dung-singleton/) `AudioManager` được gắn cờ `DontDestroyOnLoad`.
- Một static dictionary cache dữ liệu vật phẩm trong `InventoryService`.
- Một Event Bus toàn cục giữ các delegate lắng nghe sự kiện.

Một lỗi phổ biến là `AudioManager` nạp nhạc nền của màn chơi bằng `LoadAssetAsync`, rồi cất handle đó vào một danh sách nội bộ để dùng lại. Khi người chơi chuyển từ màn Dungeon về sảnh Main Menu, `AudioManager` vì nằm ở `DontDestroyOnLoad` nên vẫn sống nhăn răng, và biến handle nhạc nền kia vẫn được lưu giữ nguyên vẹn.

Vì `RefCount` của file nhạc nền không bao giờ chạm về 0, toàn bộ AssetBundle âm thanh của màn chơi cũ tiếp tục bị khóa cứng trên RAM từ màn này qua màn khác.

---

## 3. Quy trình 3 bước dùng Profiler định vị chính xác thủ phạm

Khi đối mặt với sự cố đổi Scene không hạ RAM, đây là quy trình chẩn đoán chuẩn mực giúp bắt đúng gốc rễ vấn đề trong vòng 5 phút:

```mermaid
flowchart LR
    subgraph STEP1["Bước 1: Addressables Profiler"]
        direction TB
        P1["Bật module Addressable Assets"]
        P2["Chọn frame vừa về Home"]
        P3["Lọc Bundle còn RefCount > 0"]
        P1 --> P2 --> P3
    end

    subgraph STEP2["Bước 2: Memory Profiler Diff"]
        direction TB
        M1["Snapshot 1: Home ban đầu"]
        M2["Snapshot 2: Về lại Home"]
        M3["So sánh tab Unity Objects"]
        M1 --> M2 --> M3
    end

    subgraph STEP3["Bước 3: Đóng gói Scene Scope"]
        direction TB
        S1["Tạo Scope quản lý Scene"]
        S2["Tự động dọn trong OnDestroy"]
        S3["Nạp ở đâu, chết theo ở đó"]
        S1 --> S2 --> S3
    end

    STEP1 -->|"Xác định Bundle kẹt"| STEP2
    STEP2 -->|"Định vị con trỏ giữ"| STEP3
```

### Bước 1: Soi Native Memory trên Addressables Profiler Module

Để kiểm tra xem những gói Bundle nào của màn chơi cũ chưa được giải phóng:

1. Mở menu `Window > Analysis > Profiler`.
2. Bấm vào `Profiler Modules` ở góc trên, tích chọn `Addressable Assets`.
3. Vào `Edit > Preferences > Addressables` (hoặc mở cửa sổ `Addressables Groups`, vào `Tools > Preferences`), đảm bảo đã tích chọn **Debug Build Layout**.
4. Chạy game với `Play Mode Script: Use Existing Build` (hoặc `Simulate Groups`).
5. Cho game chạy vào màn Dungeon, sau đó chuyển Scene quay về sảnh Main Menu. Dừng Profiler ở frame ngay sau khi về sảnh.

Quan sát danh sách bundle:

- Nếu thấy bundle của màn Dungeon (ví dụ `dungeon_environment.bundle`) vẫn hiển thị màu xanh lá (đang nạp trên RAM), hãy click vào bundle đó để xem danh sách các asset đang nạp (**Loaded Assets**).
- Bất kỳ asset nào trong danh sách Loaded Assets có `RefCount > 0` chính là “mỏ neo” đang giữ chân cả Bundle đó trên RAM. (Tùy chọn **Assets not loaded** chỉ dùng để kiểm tra những asset thừa thãi cùng gói nhưng chưa từng được nạp).

### Bước 2: Chụp và so sánh 2 Snapshot trên Memory Profiler

Nếu cần biết chính xác đối tượng C# nào đang giữ tham chiếu native tới asset:

1. Mở cửa sổ `Window > Analysis > Memory Profiler`.
2. **Snapshot 1:** Chụp tại màn hình sảnh Main Menu trước khi vào chơi.
3. Chơi một ván game trong Dungeon, sau đó bấm thoát về lại đúng màn hình sảnh Main Menu ban đầu.
4. **Snapshot 2:** Chụp tại màn hình sảnh Main Menu lúc này.
5. Mở tab **Compare Snapshots**, lọc theo nhóm đối tượng `Unity Objects`, sắp xếp theo `Native Size`:
  - Kiểm tra các mục `AssetBundle` và `Texture2D` nằm ở phần chênh lệch (Differing Objects).
  - Click vào từng Texture bị rò rỉ, nhìn sang bảng **References** bên phải để xem con trỏ native đang bị giữ bởi GameObject nào hay static field nào.

### Bước 3: Áp dụng kiến trúc Scene-Scoped Asset Tracker

Thay vì phó mặc việc gọi `Release` cho hàng chục component rải rác, giải pháp kiến trúc sạch nhất là gom toàn bộ quyền sở hữu nạp tài nguyên vào một **Scene Asset Scope**:

- Mỗi Scene có một GameObject mang script `SceneAssetScope`.
- Bất kỳ script nào trong Scene muốn nạp asset đều phải thông qua Scope này.
- Khi Scene bị dỡ bỏ, hàm `OnDestroy` của `SceneAssetScope` sẽ tự động duyệt toàn bộ danh sách handle đã nạp và gọi `Addressables.Release` sạch sẽ.
- Nguyên tắc cốt tử: **Nạp ở Scene nào, bắt buộc phải chết theo Scene đó!**

---

## 4. Code minh họa: Từ SceneAssetScope đến Kiểm chứng Vòng đời bằng Unit Test

Trong một dự án game Action RPG vượt ải mà team mình từng phát triển, mỗi màn chơi có tới hàng chục đợt quái với hiệu ứng kỹ năng và âm thanh đặc thù. Đội ngũ kỹ thuật áp mức trần Native RAM cho mỗi Scene Gameplay không được vượt quá 600MB trên các thiết bị di động tầm trung. Nhằm tránh việc anh em dev gameplay gọi nạp asset tùy tiện khắp các script rồi quên giải phóng lúc hết trận, giải pháp chuẩn mực nhất là đưa toàn bộ việc nạp tài nguyên về một người gác cổng tập trung: `SceneAssetScope`.

### Code mẫu Production: SceneAssetScope quản lý tập trung vòng đời Scene

Dưới đây là triển khai của một `SceneAssetScope` gắn trên GameObject quản lý trong Scene, bảo đảm kiểm soát bất đồng bộ an toàn và tự động thu hồi 100% handle khi Scene bị hủy:

```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

public class SceneAssetScope : MonoBehaviour
{
    private readonly List<AsyncOperationHandle> _trackedHandles = new();
    private bool _isDisposed;

    // Nạp asset thông qua Scope để được bảo hộ vòng đời tự động
    public async Task<T> LoadAssetAsync<T>(string address)
    {
        if (_isDisposed)
        {
            throw new InvalidOperationException($"SceneAssetScope trên Scene '{gameObject.scene.name}' đã bị hủy.");
        }

        var handle = Addressables.LoadAssetAsync<T>(address);
        _trackedHandles.Add(handle);

        var result = await handle.Task;

        // Phòng vệ nếu Scene bị dỡ bỏ trong lúc đang nạp dở I/O
        if (_isDisposed || this == null)
        {
            return default;
        }

        return result;
    }

    // Tự động thu hồi sạch sẽ toàn bộ handle khi Scene bị dỡ bỏ
    public void ReleaseAll()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        for (int i = _trackedHandles.Count - 1; i >= 0; i--)
        {
            var handle = _trackedHandles[i];
            if (handle.IsValid())
            {
                Addressables.Release(handle);
            }
        }

        _trackedHandles.Clear();
    }

    private void OnDestroy()
    {
        ReleaseAll();
    }
}
```

### Bộ mô phỏng Pure C#: Tái hiện rò rỉ Scene và giải pháp kiểm chứng qua Unit Test

 Note

Bộ code mô phỏng Pure C# dưới đây được xây dựng độc lập nhằm tái hiện chính xác kịch bản thực tế: Việc bỏ quên handle khi chuyển Scene sẽ làm rò rỉ Bundle ra sao, và cơ chế Scene Scope sẽ giải quyết triệt để bài toán này như thế nào trong các đợt kiểm thử Unit Test tự động.

```csharp
public class MockBundle
{
    public string Name { get; }
    public int RefCount { get; private set; }
    public bool IsInMemory => RefCount > 0;

    public MockBundle(string name)
    {
        Name = name;
        RefCount = 0;
    }

    public void Retain() => RefCount++;
    public void Release()
    {
        if (RefCount <= 0) throw new InvalidOperationException($"Bundle {Name} RefCount = 0.");
        RefCount--;
    }
}

public class MockHandle : IDisposable
{
    private readonly MockBundle _bundle;
    public string AssetAddress { get; }
    public bool IsValid { get; private set; }

    public MockHandle(string address, MockBundle bundle)
    {
        AssetAddress = address;
        _bundle = bundle;
        _bundle.Retain();
        IsValid = true;
    }

    public void Release()
    {
        if (!IsValid) throw new InvalidOperationException("Double release trên handle.");
        IsValid = false;
        _bundle.Release();
    }

    public void Dispose()
    {
        if (IsValid) Release();
    }
}

public class MockScene
{
    public string SceneName { get; }
    public List<MockHandle> TrackedHandles { get; } = new();
    public bool IsLoaded { get; private set; }

    public MockScene(string name)
    {
        SceneName = name;
        IsLoaded = true;
    }

    public MockHandle TrackHandle(MockHandle handle)
    {
        TrackedHandles.Add(handle);
        return handle;
    }

    public void UnloadScene()
    {
        IsLoaded = false;
        // Tự động dọn sạch mọi handle gắn với vòng đời Scene này
        for (int i = TrackedHandles.Count - 1; i >= 0; i--)
        {
            var h = TrackedHandles[i];
            if (h.IsValid)
            {
                h.Release();
            }
        }
        TrackedHandles.Clear();
    }
}

[TestFixture]
public class SceneTransitionMemoryTests
{
    private MockBundle _gameplayBundle;

    [SetUp]
    public void SetUp()
    {
        _gameplayBundle = new MockBundle("dungeon_environment.bundle");
    }

    [Test]
    public void SceneTransition_WithoutScope_OrphansHandlesAndLeaksBundle()
    {
        // 1. Vào màn Dungeon, nạp 2 asset riêng lẻ nhưng không quản lý handle
        var slashVfxHandle = new MockHandle("VFX/SlashFx", _gameplayBundle);
        var monsterRoarHandle = new MockHandle("Audio/MonsterRoar", _gameplayBundle);

        Assert.AreEqual(2, _gameplayBundle.RefCount);
        Assert.IsTrue(_gameplayBundle.IsInMemory);

        // 2. Thoát Scene về sảnh Main Menu: GameObject bị hủy nhưng 2 handle bị bỏ quên
        // Tái hiện lỗi: Handle mồ côi làm bundle kẹt cứng trên RAM
        Assert.IsTrue(slashVfxHandle.IsValid);
        Assert.IsTrue(monsterRoarHandle.IsValid);
        Assert.AreEqual(2, _gameplayBundle.RefCount, "RefCount không hề giảm sau khi đổi Scene.");
        Assert.IsTrue(_gameplayBundle.IsInMemory, "Bundle Dungeon vẫn bị neo giữ trên RAM Native!");
    }

    [Test]
    public void SceneTransition_WithScope_ReleasesAllHandlesAndUnloadsBundle()
    {
        var dungeonScene = new MockScene("DungeonLevel_01");

        // Nạp asset thông qua Scope quản lý của Scene
        dungeonScene.TrackHandle(new MockHandle("VFX/SlashFx", _gameplayBundle));
        dungeonScene.TrackHandle(new MockHandle("Audio/MonsterRoar", _gameplayBundle));

        Assert.AreEqual(2, _gameplayBundle.RefCount);
        Assert.IsTrue(_gameplayBundle.IsInMemory);

        // Thoát Scene về Home: SceneScope tự động xả sạch toàn bộ handle đã đăng ký
        dungeonScene.UnloadScene();

        Assert.IsFalse(dungeonScene.IsLoaded);
        Assert.AreEqual(0, _gameplayBundle.RefCount, "Toàn bộ RefCount phải về 0.");
        Assert.IsFalse(_gameplayBundle.IsInMemory, "Bundle phải được giải phóng hoàn toàn khỏi RAM!");
    }

    [Test]
    public void PersistentManager_HoldingHandle_PreventsBundleUnloadAcrossScenes()
    {
        var dungeonScene = new MockScene("DungeonLevel_01");
        dungeonScene.TrackHandle(new MockHandle("VFX/SlashFx", _gameplayBundle));

        // Tái hiện nghi phạm 2: Một AudioManager (DontDestroyOnLoad) giữ riêng handle nhạc nền
        var persistentBgmHandle = new MockHandle("Audio/BossTheme", _gameplayBundle);

        Assert.AreEqual(2, _gameplayBundle.RefCount);

        // Thoát Scene về sảnh: SceneScope dọn dẹp phần của Scene
        dungeonScene.UnloadScene();

        // Nhưng vì Persistent Manager chưa dỡ handle nhạc nền, Bundle VẪN KẸT LẠI TRÊN RAM!
        Assert.AreEqual(1, _gameplayBundle.RefCount);
        Assert.IsTrue(_gameplayBundle.IsInMemory, "Bundle vẫn kẹt trên RAM vì Persistent Manager neo giữ.");

        // Chỉ khi Persistent Manager chủ động giải phóng handle, bundle mới dỡ sạch
        persistentBgmHandle.Release();
        Assert.AreEqual(0, _gameplayBundle.RefCount);
        Assert.IsFalse(_gameplayBundle.IsInMemory, "Bundle được dỡ bỏ hoàn toàn.");
    }

    [Test]
    public void DoubleRelease_ThrowsInvalidOperationException()
    {
        var handle = new MockHandle("VFX/SlashFx", _gameplayBundle);
        handle.Release();

        // Kiểm tra cơ chế phòng vệ chống lỗi double release
        Assert.Throws<InvalidOperationException>(() =>
        {
            handle.Release();
        });
    }
}
```

---

## 5. Bảng so sánh Trade-off: Quản lý Handle tự do vs Quản lý theo Scene Scope

| Tiêu chí kỹ thuật | Nạp tự do trong từng Component | Quản lý tập trung qua SceneScope | Quản lý qua DI Container (VContainer/Zenject) |
| --- | --- | --- | --- |
| **Độ tiện lợi ban đầu** | Rất cao, gọi 1 dòng code ở bất kỳ đâu | Trung bình, cần inject hoặc tham chiếu Scope | Đòi hỏi thiết lập Lifetime Scope chặt chẽ ngay từ đầu |
| **Rủi ro rò rỉ RAM khi đổi Scene** | Rất cao, phụ thuộc vào ý thức viết OnDestroy | Cực kỳ thấp, tự động thu hồi khi Scene dỡ bỏ | Gần như bằng 0, hủy tự động theo Scope Container |
| **Độ khó khi debug trên Profiler** | Rất khó, phải lục từng component để tìm handle | Dễ dàng, chỉ cần kiểm tra trạng thái của Scope | Rất dễ, inspect được cây dependency graph |
| **Khả năng chia sẻ Asset giữa các Scene** | Dễ chia sẻ tùy tiện, dễ biến thành Persistent Leak | Cần chuyển giao quyền sở hữu rõ ràng sang Global | Rõ ràng qua việc đăng ký ở RootScope hay SceneScope |
| **Phù hợp với quy mô dự án** | Game nhỏ, prototype, game jam vài ngày | Dự án game vừa và lớn, kiến trúc hướng module | Dự án lớn nhiều team, yêu cầu clean architecture |

---

## 6. Đúc kết thực tế khi vận hành dự án

- **Đừng tin vào sự dọn dẹp kỳ diệu khi đổi Scene:** Với Addressables, Scene đổi chỉ có nghĩa là các GameObject trên Hierarchy biến mất. Toàn bộ các gói AssetBundle và Texture trên Native RAM chỉ biến mất khi anh em đã thanh toán sòng phẳng từng chiếc `AsyncOperationHandle`.
- **Nghi ngờ `LoadAssetAsync` trước, đừng đổ oan cho `InstantiateAsync`:** Các instance sinh ra từ `InstantiateAsync` thường được Addressables tự thu hồi khi Scene dỡ bỏ (miễn là không bị `Object.Destroy` thủ công hay đưa sang `DontDestroyOnLoad`). Thủ phạm khiến RAM đứng im 90% xuất phát từ những lệnh `LoadAssetAsync` rải rác mà lập trình viên quên viết hàm `Release` trong `OnDestroy`.
- **Cẩn trọng tối đa với các đối tượng DontDestroyOnLoad:** Bất kỳ Singleton, Service hay AudioManager toàn cục nào cầm giữ handle của một asset địa phương (local scene asset) đều sẽ biến thành chiếc mỏ neo giữ chết cả gói bundle của màn chơi đó trong RAM.
- **Biến việc Snapshot Diff thành thói quen:** Trước mỗi bản build nộp cho QA hoặc phát hành, hãy dành 10 phút dùng Memory Profiler chụp 2 snapshot trước và sau khi đổi Scene. Đó là tấm lưới bảo hiểm vững chắc nhất giúp game của anh em không bao giờ bị người chơi đánh giá 1 sao vì lỗi văng game vớ vẩn.
