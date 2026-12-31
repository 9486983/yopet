using yopet.Core.Models;

namespace yopet.Core.Interfaces;

/// <summary>Petdex 宠物加载服务</summary>
public interface IPetdexService
{
    List<string> GetInstalledPetIds();
    PetdexManifest? LoadManifest(string petId);
    string? GetSpritesheetPath(string petId);
    PetDefinition? ToPetDefinition(string petId);

    /// <summary>卸载宠物：删除各根目录下该宠物的目录。返回是否真的删除了内容。</summary>
    bool UninstallPet(string petId);
}
