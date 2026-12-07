using System.Collections.Generic;
using LostSignal.FieldService;
using TicketStatus = LostSignal.FieldService.ControllerFailureTicket.Status;

namespace KeepDriving
{
    internal sealed class FieldPager
    {
        private readonly Ticket[] tickets =
        {
            new("HC-017", "Missed check-ins"),
            new("HC-042", "Low charging output"),
            new("HC-063", "Weak transmission"),
            new("HC-062", "Bad cat"),
            new("HC-163", "Dog will not pee"),
            new("HC-666", "Girlfriend is mad"),
            new("HC-65060", "Probably breaking up")
        };

        private readonly ControllerFailureTicket controller = new();

        public IReadOnlyList<Ticket> Messages => tickets;
        public bool IsRebooting => controller.State == TicketStatus.Rebooting;

        public int UnreadCount
        {
            get
            {
                int count = 0;
                foreach (var message in tickets)
                {
                    if (message.Unread)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public void MarkAsRead(int index)
        {
            tickets[index].Unread = false;
        }

        public void CloseTicket(int index)
        {
            var ticket = tickets[index];
            if (index == 0)
            {
                ticket.Write(controller.Close());
            }
            ticket.Closed = true;
            MarkAsRead(index);
            ticket.Pinned = false;
        }

        public string RunCommand(string command)
        {
            return controller.RunCommand(command);
        }

        public void Advance(float elapsed)
        {
            var previous = controller.State;
            controller.Advance(elapsed, tickets[0].Write);
            if (previous != TicketStatus.ReadyToClose && controller.State == TicketStatus.ReadyToClose)
            {
                Verify(tickets[0]);
            }
        }

        public static void Verify(Ticket ticket)
        {
            ticket.Verified = true;
            ticket.Unread = true;
        }

    }
}
