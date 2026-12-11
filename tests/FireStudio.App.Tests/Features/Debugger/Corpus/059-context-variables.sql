-- run: select * from context_demo
create procedure context_demo returns (u varchar(31), t integer, v varchar(20))
as
begin
  u = current_user;
  t = rdb$set_context('USER_TRANSACTION', 'k', 'v1');
  v = rdb$get_context('USER_TRANSACTION', 'k');
  suspend;
end
