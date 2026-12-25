namespace Back.Models.Network.ResponseDto;
/// <summary>
/// Wake on LANの対象機器の起動状態
/// </summary>
/// <param name="MacAddress">MACアドレス</param>
/// <param name="IsAlive">pingに応答したか</param>
public record WakeOnLanTargetStatus(string MacAddress, bool IsAlive);
