namespace BankApiAbp.Banking;

public static class BankingPermissions
{
    public const string GroupName = "Banking";

    public static class Customers
    {
        public const string Default = GroupName + ".Customers";
        public const string Create = Default + ".Create";
        public const string Read = Default + ".Read";
        public const string List = Default + ".List";
    }

    public static class Accounts
    {
        public const string Default = GroupName + ".Accounts";
        public const string Create = Default + ".Create";
        public const string Read = Default + ".Read";
        public const string List = Default + ".List";
        public const string Deposit = Default + ".Deposit";
        public const string Withdraw = Default + ".Withdraw";
        public const string Transfer = Default + ".Transfer";
        public const string Statement = Default + ".Statement";
        public const string Summary = Default + ".Summary";

        // Ödeme sağlayıcısı üzerinden kendi hesabına bakiye yükleme talebi.
        public const string TopUp = Default + ".TopUp";

        // Personel izni: hesap açılışında başlangıç bakiyesi belirleme.
        public const string SetInitialBalance = Default + ".SetInitialBalance";
    }

    public static class DebitCards
    {
        public const string Default = GroupName + ".DebitCards";
        public const string Create = Default + ".Create";
        public const string Read = Default + ".Read";
        public const string List = Default + ".List";
        public const string Spend = Default + ".Spend";
        public const string SpendSummary = Default + ".SpendSummary";
        public const string AdminList = GroupName + ".DebitCards.AdminList";
    }

    public static class CreditCards
    {
        public const string Default = GroupName + ".CreditCards";
        public const string Create = Default + ".Create";
        public const string Read = Default + ".Read";
        public const string List = Default + ".List";
        public const string Spend = Default + ".Spend";
        public const string Pay = Default + ".Pay";
        public const string SpendSummary = Default + ".SpendSummary";
        public const string AdminList = GroupName + ".CreditCards.AdminList";

        // Personel izni: kredi kartı limitini belirleme.
        public const string SetLimit = Default + ".SetLimit";
    }

    public static class Transactions
    {
        public const string Default = GroupName + ".Transactions";
        public const string List = Default + ".List";
        public const string Read = Default + ".Read";
    }

    public static class Events
    {
        public const string Default = GroupName + ".Events";
        public const string Manage = Default + ".Manage";
    }

    public static class Reconciliation
    {
        public const string Default = GroupName + ".Reconciliation";

        // Personel izni: ledger/bakiye mutabakatını çalıştırma ve sonuçlarını görme.
        public const string Run = Default + ".Run";

        // Personel izni: açıklanmış ledger farkını düzeltme kaydıyla kapatma.
        public const string Adjust = Default + ".Adjust";
    }

    public static class Dashboard
    {
        public const string Default = GroupName + ".Dashboard";
        public const string Summary = Default + ".Summary";
    }
}