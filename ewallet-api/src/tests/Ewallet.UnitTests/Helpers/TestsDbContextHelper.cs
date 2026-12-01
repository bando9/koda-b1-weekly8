using Ewallet.Application.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Moq;

namespace Ewallet.UnitTests.Helpers;

public static class TestDbContextHelper
{
    public static (Mock<IAppDbContext> DbMock, Mock<IDbContextTransaction> TxMock) CreateMockDbContext()
    {
        var dbMock = new Mock<IAppDbContext>();
        var txMock = new Mock<IDbContextTransaction>();

        var options = new DbContextOptionsBuilder<DbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var dummyContext = new DbContext(options);
        var databaseFacadeMock = new Mock<DatabaseFacade>(dummyContext);

        databaseFacadeMock
            .Setup(d => d.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(txMock.Object);

        dbMock.SetupGet(d => d.Database).Returns(databaseFacadeMock.Object);
        dbMock.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        dbMock.SetupGet(d => d.ChangeTracker).Returns(dummyContext.ChangeTracker);

        return (dbMock, txMock);
    }

    public static TimeProvider CreateFixedTimeProvider(DateTimeOffset fixedUtcNow)
    {
        var timeMock = new Mock<TimeProvider>();
        timeMock.Setup(t => t.GetUtcNow()).Returns(fixedUtcNow);
        return timeMock.Object;
    }
}
