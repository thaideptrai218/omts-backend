using OMTS.Application.Common.Interfaces;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Employees;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Employees;

/// <summary>The Zone Manager only views the employees of its zones: it never maintains one and never receives the personal and bank details.</summary>
public class ZoneManagerEmployeeViewTests
{
    private static readonly Guid Zone = Guid.NewGuid();

    private sealed class Catalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => "WORKING";

        public string DisplayNameOf(int statusId) => "Working";
    }

    /// <summary>The caller as <see cref="EmployeeCallerAccess"/> builds it for an account holding the fixed role in one zone.</summary>
    private static EmployeeCaller CallerHolding(FixedRole role)
    {
        var access = new AccountAccess(Guid.NewGuid(), SubjectType.Staff, false, [new ZoneGrant(Zone, Guid.NewGuid(), role.Code, role.Name, role.GrantedPermissions)]);
        return new EmployeeCaller(
            false,
            access.PermittedZonesFor(PermissionFunctions.LaborWorkers, PermissionAction.Edit),
            access.PairZonesFor(PermissionFunctions.LaborWorkers, PermissionAction.View),
            new DateOnly(2026, 12, 9));
    }

    private static Employee Worker()
    {
        var employee = new Employee
        {
            Code = "NV000001",
            FullName = "Le Minh Tuan",
            Birthday = new DateOnly(1988, 3, 14),
            IdNumber = "131351161656",
            Address = "12 Bach Dang",
            Notes = "private",
            BankAccount = new BankAccountInfo { BankName = "Vietcombank", AccountNumber = "999900000011", AccountHolderName = "LE MINH TUAN" },
        };
        employee.WorkingZones.Add(new EmployeeWorkingZone { ZoneId = Zone });
        return employee;
    }

    private static EmployeeViewBuilder Builder() => new(new Catalog(), new FixedTimeProvider(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.FromHours(7))));

    [Fact]
    public void The_zone_manager_sees_the_employee_of_its_zone_but_cannot_maintain_it()
    {
        var caller = CallerHolding(FixedRoles.ZoneManager);

        Assert.True(caller.Sees(Worker()));
        Assert.False(caller.Maintains(Worker()));
    }

    [Fact]
    public void The_zone_manager_gets_no_personal_or_bank_data_in_the_detail_or_the_list()
    {
        var caller = CallerHolding(FixedRoles.ZoneManager);

        var view = Builder().View(Worker(), caller, hasStaffAccount: false);
        Assert.False(view.CanMaintain);
        Assert.Null(view.Birthday);
        Assert.Null(view.IdNumber);
        Assert.Null(view.Address);
        Assert.Null(view.Notes);
        Assert.Null(view.BankAccount);

        var row = Builder().ListItem(Worker(), caller);
        Assert.False(row.CanMaintain);
        Assert.Null(row.IdNumber);
        Assert.Null(row.Birthday);
        Assert.Null(row.Address);
    }

    [Fact]
    public void The_zone_manager_holds_no_right_to_create_edit_or_import_employees()
    {
        var actions = FixedRoles.ZoneManager.Permissions.Single(p => p.FunctionCode == PermissionFunctions.LaborWorkers).Actions;

        Assert.Equal([PermissionAction.View], actions);
    }
}
