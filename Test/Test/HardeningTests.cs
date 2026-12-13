using Domain.Entities;
using Domain.Enums;
using Domain.Errors;
using Domain.Exceptions;
using static Test.TestData;

namespace Test;

public class LoginLockoutTests
{
    private static User Cook() => User.CreateStaff("Usuario Cocina", "cocina", null, null, "hash", UserRole.Cook);

    [Fact]
    public void Five_wrong_passwords_lock_the_account()
    {
        var user = Cook();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
            user.RegisterFailedLogin(Now);

        Assert.True(user.IsLockedOut(Now));
        Assert.Equal(User.MaxFailedLoginAttempts, user.FailedLoginCount);
    }

    [Fact]
    public void Lockout_expires_after_the_configured_duration()
    {
        var user = Cook();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
            user.RegisterFailedLogin(Now);

        Assert.False(user.IsLockedOut(Now + User.LockoutDuration));
    }

    [Fact]
    public void Successful_login_clears_the_counter()
    {
        var user = Cook();
        user.RegisterFailedLogin(Now);
        user.RegisterLogin(Now.AddSeconds(1));

        Assert.False(user.IsLockedOut(Now.AddMinutes(1)));
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Null(user.LastFailedLoginAt);
        Assert.Null(user.LockoutUntil);
    }

    [Fact]
    public void Attempts_outside_the_window_start_a_new_count()
    {
        var user = Cook();
        for (var i = 0; i < User.MaxFailedLoginAttempts - 1; i++)
            user.RegisterFailedLogin(Now);

        user.RegisterFailedLogin(Now + User.FailedLoginWindow + TimeSpan.FromSeconds(1));

        Assert.Equal(1, user.FailedLoginCount);
        Assert.False(user.IsLockedOut(Now.AddMinutes(1)));
    }
}

public class SessionLimitTests
{
    [Fact]
    public void Zero_means_unlimited_and_other_values_are_kept()
    {
        Assert.Equal(0, Settings(maxConcurrentUsers: 0).MaxConcurrentUsers);
        Assert.Equal(25, Settings(maxConcurrentUsers: 25).MaxConcurrentUsers);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Out_of_range_limits_are_rejected(int limit) =>
        Assert.Throws<DomainException>(() => Settings(maxConcurrentUsers: limit));
}

public class ReceiptReplacementTests
{
    [Fact]
    public void A_receipt_can_be_replaced_right_after_uploading_it()
    {
        var order = TransferOrder();
        order.AttachReceipt("receipts/a.jpg", Now);
        order.AttachReceipt("receipts/b.jpg", Now.AddMinutes(5));

        Assert.Equal("receipts/b.jpg", order.ReceiptPath);
    }

    [Fact]
    public void A_receipt_cannot_be_swapped_after_the_review_window()
    {
        var order = TransferOrder();
        order.AttachReceipt("receipts/a.jpg", Now);

        var ex = Assert.Throws<DomainException>(() =>
            order.AttachReceipt("receipts/b.jpg", Now.AddMinutes(11)));

        Assert.Equal(ErrorCodes.ReceiptLocked, ex.Code);
    }

    [Fact]
    public void A_rejected_receipt_can_always_be_replaced()
    {
        var order = TransferOrder();
        order.AttachReceipt("receipts/a.jpg", Now);
        order.RejectPayment(adminId: 1, "La foto está borrosa.", Now.AddMinutes(2));
        order.AttachReceipt("receipts/b.jpg", Now.AddMinutes(30));

        Assert.Equal("receipts/b.jpg", order.ReceiptPath);
    }
}

public class IdempotencyKeyTests
{
    [Fact]
    public void The_key_is_trimmed_and_blank_values_are_ignored()
    {
        var withKey = Order.Create("ABC123", "Ana Cliente", "3009998877", null, "Centro",
            [(Burger(), 1)], PaymentMethod.Transfer, null, 25, Now, "  retry-1  ");
        var blank = Order.Create("ABC124", "Ana Cliente", "3009998877", null, "Centro",
            [(Burger(), 1)], PaymentMethod.Transfer, null, 25, Now, "   ");

        Assert.Equal("retry-1", withKey.IdempotencyKey);
        Assert.Null(blank.IdempotencyKey);
    }
}
