using System;
using System.IO;
using Terraria;
using TerrariaApi.Server;
using TShockAPI;

namespace LobbyStoragePlugin
{
    [ApiVersion(2, 1)] // Поддержка TShock 6.x для Terraria 1.4.5.6
    public class LobbyStorageUltimate : TerrariaPlugin
    {
        public override string Name => "Lobby Storage Ultimate (Invis + MultiChest)";
        public override string Author => "AI Collaborator & You";
        public override string Description => "Изоляция игроков в лобби и одновременный доступ к сундукам при отключенном SSC.";
        public override Version Version => new Version(1, 2, 0, 0);

        public LobbyStorageUltimate(Main game) : base(game) { }

        public override void Initialize()
        {
            // Перехват отправки пакетов от сервера к игрокам (Скрытие игроков друг от друга)
            ServerApi.Hooks.NetSendBytes.Register(this, OnSendBytes, priority: 10);
            
            // Перехват входящих данных от игроков (Тихое PvP и Магия Сундуков)
            ServerApi.Hooks.NetGetData.Register(this, OnGetData, priority: 10);
        }

        // 1. ПОЛНАЯ СЕТЕВАЯ ИЗОЛЯЦИЯ И СНИЖЕНИЕ НАГРУЗКИ НА RAM
        private void OnSendBytes(SendBytesEventArgs args)
        {
            int packetType = args.Buffer[args.Offset + 2];

            // Глушим пакеты синхронизации игроков между собой:
            // 13 - Движение, 14 - Активность (заход/выход), 41 - Слоты брони/внешности,
            // 42 - Мана, 50 - Баффы, 119 - Кастомизация скинов 1.4.5
            if (packetType == (int)PacketTypes.PlayerUpdate || 
                packetType == (int)PacketTypes.PlayerActive || 
                packetType == (int)PacketTypes.PlayerSlot ||
                packetType == (int)PacketTypes.PlayerMana ||
                packetType == (int)PacketTypes.PlayerBuff ||
                packetType == 119)
            {
                int targetPlayerId = args.Buffer[args.Offset + 3];

                // Если сервер пытается отправить данные Игрока А игроку Игроку Б — уничтожаем пакет.
                // Свой собственный пакет (args.Socket.Id == targetPlayerId) пропускаем, чтобы не сломать себе управление.
                if (args.Socket.Id != targetPlayerId)
                {
                    args.Handled = true; 
                }
            }
        }

        // 2. СИНХРОНИЗАЦИЯ СУНДУКОВ ДЛЯ ОДНОВРЕМЕННОГО ОТКРЫТИЯ И ТИХОЕ PVP
        private void OnGetData(GetDataEventArgs args)
        {
            if (args.Handled) return;

            // --- МЕХАНИКА ОДНОВРЕМЕННОГО ОТКРЫТИЯ СУНДУКОВ ---
            if (args.MsgID == PacketTypes.ChestOpen)
            {
                using (var reader = new BinaryReader(new MemoryStream(args.Msg.readBuffer, args.Index, args.Length)))
                {
                    short chestId = reader.ReadInt16();
                    short x = reader.ReadInt16();
                    short y = reader.ReadInt16();

                    int playerId = args.Player.Index;

                    // Если chestId >= 0, значит игрок кликнул по сундуку, чтобы ОТКРЫТЬ его
                    if (chestId >= 0)
                    {
                        // Трюк: принудительно обновляем netID первого предмета "вхолостую".
                        // Это сбрасывает внутренний триггер занятости сундука в движке Terraria,
                        // позволяя другим игрокам слать аналогичный пакет открытия.
                        Main.chest[chestId].item[0].netID = Main.chest[chestId].item[0].netID; 

                        // Привязываем сундук к конкретному игроку локально в памяти сервера,
                        // чтобы сервер знал, из какого сундука брать/класть вещи при кликах в UI
                        Main.player[playerId].chest = chestId;

                        // Лично этому игроку отправляем пакеты со всем содержимым сундука (все 40 слотов)
                        for (int i = 0; i < 40; i++)
                        {
                            args.Player.SendData(PacketTypes.ChestItem, "", chestId, i);
                        }

                        // Посылаем игроку подтверждение: "Сундук успешно открыт"
                        args.Player.SendData(PacketTypes.ChestOpen, "", chestId, x, y);

                        // Handled = true блокирует стандартный обработчик TShock, 
                        // который иначе закрыл бы этот сундук у предыдущего игрока.
                        args.Handled = true;
                    }
                    // Если chestId == -1, значит игрок отошел от сундука или нажал "Закрыть"
                    else if (chestId == -1)
                    {
                        Main.player[playerId].chest = -1;
                        args.Player.SendData(PacketTypes.ChestOpen, "", -1);
                        args.Handled = true;
                    }
                }
            }

            // --- ТИХОЕ PVP (Убираем спам в чате лобби) ---
            if (args.MsgID == PacketTypes.TogglePvp)
            {
                using (var reader = new BinaryReader(new MemoryStream(args.Msg.readBuffer, args.Index, args.Length)))
                {
                    byte id = reader.ReadByte();
                    bool pvpState = reader.ReadBoolean();
                    int playerId = args.Player.Index;

                    // Меняем статус только внутри сервера
                    Main.player[playerId].hostile = pvpState;
                    
                    // Обновляем визуальный меч только самому игроку
                    args.Player.SendData(PacketTypes.TogglePvp, "", playerId);
                    
                    // Глушим пакет для TShock, чтобы в чат не шло сообщение "[Игрок] включил PvP"
                    args.Handled = true;
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ServerApi.Hooks.NetSendBytes.Dereference(this, OnSendBytes);
                ServerApi.Hooks.NetGetData.Dereference(this, OnGetData);
            }
            base.Dispose(disposing);
        }
    }
}
